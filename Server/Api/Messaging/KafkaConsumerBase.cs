// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.BcfMaint.Api.Options;
using Gaeco.BcfMaint.Domain.Repositories;
using Confluent.Kafka;
using Microsoft.Extensions.Options;

namespace Gaeco.BcfMaint.Api.Messaging;

/// <summary>A consumed message, decoded; <see cref="Value"/> is null for a tombstone.</summary>
/// <param name="IsReplay">
/// True while a partition without a stored checkpoint is read up to the end it had at assignment:
/// the projection is being rebuilt from history, and side effects (graph events) that were already
/// sent the first time must not be sent again.
/// </param>
public sealed record ConsumedMessage(
    string Topic,
    int Partition,
    long Offset,
    string? Key,
    string? Value,
    IReadOnlyDictionary<string, string> Headers,
    DateTime Timestamp,
    bool IsReplay);

/// <summary>
/// Kafka consumer with checkpoints in the app database (pattern of ESG-KPI-Aggregator/IFC-Importer):
/// the start position of every assigned partition comes from <see cref="ICheckpointRepository"/>,
/// the checkpoint moves after each handled message, a failing message is retried (seek back).
/// </summary>
public abstract class KafkaConsumerBase(
    ILogger logger,
    IServiceProvider serviceProvider,
    IOptions<KafkaOptions> kafkaOptions) : BackgroundService
{
    protected readonly ILogger Logger = logger;
    protected readonly IServiceProvider ServiceProvider = serviceProvider;
    protected readonly KafkaOptions KafkaOptions = kafkaOptions.Value;

    /// <summary>Partition -> end offset at assignment, for partitions that had no checkpoint.</summary>
    private readonly Dictionary<(string Topic, int Partition), long> _replayUntil = [];

    protected virtual string ConsumerName => GetType().Name;

    /// <summary>The consumer group, <c>app-bcf-maint.&lt;name&gt;</c>; also the Kafka client id.</summary>
    protected abstract string ConsumerGroup { get; }

    private KafkaConnectionLog? _connectionLog;

    private KafkaConnectionLog Connection => _connectionLog ??= new KafkaConnectionLog(Logger, ConsumerGroup);

    /// <summary>Topic names and/or regex patterns (starting with ^).</summary>
    protected abstract IReadOnlyList<string> Subscriptions { get; }

    protected abstract Task ProcessMessage(ConsumedMessage message, CancellationToken cancellationToken);

    /// <summary>Partition state for the status endpoint: replaying, live or retrying a failing message, with the offset.</summary>
    public IReadOnlyDictionary<string, string> Status => _status;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _status = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunConsumerAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "{Consumer} crashed, restarting in 15s", ConsumerName);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        Logger.LogInformation("{Consumer} stopping.", ConsumerName);
    }

    private async Task RunConsumerAsync(CancellationToken stoppingToken)
    {
        var config = new ConsumerConfig
        {
            BootstrapServers = KafkaOptions.Address,
            GroupId = ConsumerGroup,
            ClientId = ConsumerGroup,
            AutoOffsetReset = AutoOffsetReset.Earliest,
            IsolationLevel = IsolationLevel.ReadCommitted,
            MessageMaxBytes = KafkaOptions.MessageMaxBytes,
            FetchMaxBytes = KafkaOptions.MessageMaxBytes,
            // Bounds the fetch queue in memory.
            QueuedMaxMessagesKbytes = 16 * 1024,
            // The checkpoint in the database is what counts; the broker only gets the offsets for
            // the lag display in Kafka UI.
            EnableAutoCommit = true,
            EnableAutoOffsetStore = false,
        };
        KafkaOptions.ApplyLogin(config);

        using var checkpointScope = ServiceProvider.CreateScope();
        var checkpoints = checkpointScope.ServiceProvider.GetRequiredService<ICheckpointRepository>();

        IConsumer<string, string>? consumerRef = null;
        using var consumer = new ConsumerBuilder<string, string>(config)
            .SetLogHandler(Connection.OnLog)
            .SetErrorHandler(Connection.OnError)
            .SetPartitionsAssignedHandler((_, partitions) => StartPositions(consumerRef!, checkpoints, partitions))
            .SetPartitionsRevokedHandler((_c, revoked) =>
            {
                foreach (var p in revoked)
                    _status.TryRemove($"{p.Topic}:{p.Partition.Value}", out var _removed);
            })
            .Build();
        consumerRef = consumer;

        try
        {
            consumer.Subscribe(Subscriptions);
            Logger.LogInformation("{Consumer} subscribed to {Subscriptions} as group {Group}",
                ConsumerName, string.Join(", ", Subscriptions), ConsumerGroup);

            await ConsumeMessages(consumer, checkpoints, stoppingToken);
        }
        finally
        {
            consumer.Close();
        }
    }

    private List<TopicPartitionOffset> StartPositions(
        IConsumer<string, string> consumer, ICheckpointRepository checkpoints, List<TopicPartition> partitions)
    {
        var stored = checkpoints.LoadAsync(ConsumerGroup).GetAwaiter().GetResult();
        var positions = new List<TopicPartitionOffset>();

        foreach (var partition in partitions)
        {
            if (stored.TryGetValue((partition.Topic, partition.Partition.Value), out var next))
            {
                positions.Add(new TopicPartitionOffset(partition, new Offset(next)));
                _replayUntil.Remove((partition.Topic, partition.Partition.Value));
                continue;
            }

            positions.Add(new TopicPartitionOffset(partition, Offset.Beginning));
            try
            {
                var end = consumer.QueryWatermarkOffsets(partition, TimeSpan.FromSeconds(10)).High.Value;
                _replayUntil[(partition.Topic, partition.Partition.Value)] = end;
            }
            catch (KafkaException ex)
            {
                // Unknown end: treat everything as live rather than risk swallowing a real change.
                Logger.LogWarning(ex, "{Consumer} could not read the end offset of {Partition}", ConsumerName, partition);
            }
        }

        Logger.LogInformation("{Consumer} assigned partitions: [{Partitions}]", ConsumerName,
            string.Join(", ", positions.Select(p => $"{p.Topic}:{p.Partition.Value}@{p.Offset}")));

        foreach (var p in positions)
            _status[$"{p.Topic}:{p.Partition.Value}"] = $"assigned@{p.Offset}";

        return positions;
    }

    private async Task ConsumeMessages(IConsumer<string, string> consumer, ICheckpointRepository checkpoints,
        CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            ConsumeResult<string, string>? result;
            try
            {
                result = await Task.Run(() => consumer.Consume(stoppingToken), stoppingToken);
            }
            catch (ConsumeException ex) when (!ex.Error.IsFatal)
            {
                Logger.LogWarning("{Consumer} consume error: {Error}", ConsumerName, ex.Error.Reason);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                continue;
            }

            if (result?.Message is null)
                continue;

            Connection.Reachable();

            var key = (result.Topic, result.Partition.Value);
            var isReplay = _replayUntil.TryGetValue(key, out var until) && result.Offset.Value < until;

            try
            {
                await ProcessMessage(new ConsumedMessage(
                    result.Topic,
                    result.Partition.Value,
                    result.Offset.Value,
                    result.Message.Key,
                    result.Message.Value,
                    ExtractHeaders(result.Message.Headers),
                    result.Message.Timestamp.UtcDateTime,
                    isReplay), stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                Logger.LogError(ex, "{Consumer} failed to handle {Topic}:{Partition}@{Offset}, retrying",
                    ConsumerName, result.Topic, result.Partition.Value, result.Offset.Value);
                // No retry limit: skipping would lose the message; the status shows the stuck partition.
                _status[$"{result.Topic}:{result.Partition.Value}"] = $"retrying@{result.Offset.Value}";
                consumer.Seek(result.TopicPartitionOffset);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                continue;
            }

            await checkpoints.SaveAsync(ConsumerGroup, result.Topic, result.Partition.Value,
                result.Offset.Value + 1, stoppingToken);

            if (isReplay && result.Offset.Value + 1 >= until)
            {
                _replayUntil.Remove(key);
                Logger.LogInformation("{Consumer} caught up on {Topic}:{Partition} at {Offset}",
                    ConsumerName, result.Topic, result.Partition.Value, result.Offset.Value);
            }

            _status[$"{result.Topic}:{result.Partition.Value}"] =
                $"{(_replayUntil.ContainsKey(key) ? "replaying" : "live")}@{result.Offset.Value + 1}";

            try
            {
                consumer.StoreOffset(result);
            }
            catch (KafkaException)
            {
                // Monitoring only.
            }
        }
    }

    private static IReadOnlyDictionary<string, string> ExtractHeaders(Headers? headers)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (headers is null)
            return result;

        foreach (var header in headers)
        {
            var bytes = header.GetValueBytes();
            result[header.Key] = bytes is null ? string.Empty : System.Text.Encoding.UTF8.GetString(bytes);
        }

        return result;
    }
}
