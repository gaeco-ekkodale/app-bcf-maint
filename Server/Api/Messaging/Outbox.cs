// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.Threading.Channels;
using Gaeco.BcfMaint.Api.Services;
using Gaeco.BcfMaint.Domain.Models;
using Gaeco.BcfMaint.Infrastructure;
using Gaeco.Graph.Contracts;
using Gaeco.UseCase.Projection;
using Microsoft.EntityFrameworkCore;

namespace Gaeco.BcfMaint.Api.Messaging;

/// <summary>
/// Adds graph changes to the outbox, in the same unit of work as the BCF change. The caller's
/// <c>SaveChangesAsync</c> commits both, so either both exist or neither (4.4, E6). The changes of one
/// call go out as one change batch.
/// </summary>
public sealed class OutboxWriter(BcfMaintDbContext db, AssignedUseCases useCases, TimeProvider clock)
{
    /// <param name="useCase">The use case the changes go to; it must be assigned to bcfMaint.</param>
    /// <param name="events">The inbox events, without use case, actor and batch.</param>
    /// <param name="actor">The Keycloak <c>sub</c> of the user who made the change.</param>
    /// <param name="topicGuid">The topic the change belongs to.</param>
    public void Add(Guid useCase, IEnumerable<InboxEvent> events, string? actor, Guid? topicGuid)
    {
        useCases.Require(useCase);
        var now = clock.GetUtcNow();
        var group = Guid.NewGuid();
        foreach (var inboxEvent in events)
        {
            var stamped = inboxEvent with { UseCaseId = useCase, Actor = actor, Source = null, BatchId = null };
            db.Outbox.Add(new OutboxMessage
            {
                Group = group,
                UseCaseId = useCase,
                EventType = GraphEventTypes.Of(stamped),
                Payload = GraphJson.Serialize(stamped),
                TopicGuid = topicGuid,
                CreatedAt = now,
            });
        }
    }
}

/// <summary>Sends one batch into the app's inbox as one Kafka transaction.</summary>
public interface IGraphChangeSender
{
    /// <param name="events">The events of the batch, each with its <c>BatchId</c>.</param>
    /// <param name="completed">The end of the batch, sent last in the same transaction.</param>
    /// <param name="cancellationToken">Aborts the batch before its commit.</param>
    Task SendAsync(IReadOnlyList<InboxEvent> events, BatchCompleted completed, CancellationToken cancellationToken);
}

/// <summary>
/// Wakes the <see cref="OutboxDispatcher"/> when new outbox messages are committed or a use case is
/// assigned. One pending wake-up is enough: the dispatcher sends everything unsent.
/// </summary>
public sealed class OutboxSignal : IOutboxNotifier
{
    private readonly Channel<bool> _channel = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    public void OutboxWritten() => Wake();

    public void Wake() => _channel.Writer.TryWrite(true);

    public async Task WaitAsync(CancellationToken cancellationToken) => await _channel.Reader.ReadAsync(cancellationToken);
}

/// <summary>
/// Sends the outbox into the inbox <c>ekkodale.gaeco.graph.inbox.app-bcf-maint</c>: once the assigned use
/// cases are known, whenever <see cref="OutboxSignal"/> says new changes were committed, and when a use
/// case is assigned. Each group is one change batch, in id order. A failed batch holds back the ones
/// behind it and is tried again after 1, 2, 4 … up to 60 s. The groups of a use case no longer assigned
/// wait (the event router would refuse them) until it is assigned again, or are dropped once it is
/// deleted (<see cref="HeldOutboxGroups"/>). Nothing runs while nothing is pending.
/// </summary>
public sealed class OutboxDispatcher(
    IServiceScopeFactory scopes,
    IGraphChangeSender sender,
    OutboxSignal signal,
    AssignedUseCases useCases,
    TimeProvider clock,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    /// <summary>The most outbox messages read at once.</summary>
    private const int ReadSize = 500;

    /// <summary>Sent outbox rows are kept this long for diagnostics (T9), then deleted.</summary>
    private static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(60);

    private readonly SemaphoreSlim _round = new(1, 1);

    private DateTimeOffset _lastPurge = DateTimeOffset.MinValue;

    private IReadOnlyCollection<Guid> _assigned = [];

    /// <summary>Pending, sent and failure state, for <c>GET /api/status</c> and the progress hub.</summary>
    public OutboxStatus Status { get; private set; } = new(0, 0, null, null);

    /// <summary>Raised after <see cref="Status"/> changed; a handler returns at once.</summary>
    public event EventHandler? Changed;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _assigned = useCases.All;
        useCases.Changed += OnUseCasesChanged;
        try
        {
            await RunAsync(stoppingToken);
        }
        finally
        {
            useCases.Changed -= OnUseCasesChanged;
        }
    }

    /// <summary>A use case assigned (again): its held groups can go out.</summary>
    private void OnUseCasesChanged(object? sender, EventArgs e)
    {
        var now = useCases.All;
        var before = Interlocked.Exchange(ref _assigned, now);
        if (now.Any(u => !before.Contains(u)))
            signal.Wake();
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        var delay = TimeSpan.FromSeconds(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await useCases.WaitListedAsync(stoppingToken);
                await DispatchAsync(stoppingToken);
                await PurgeAsync(stoppingToken);
                if (Status.BlockedAt is null)
                {
                    delay = TimeSpan.FromSeconds(1);
                    // Changes left: the round stopped while the use cases were listed anew.
                    if (Status.Pending == 0)
                        await signal.WaitAsync(stoppingToken);
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Outbox round failed.");
            }

            // A batch failed: try again after a growing delay.
            try
            {
                await Task.Delay(delay, clock, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxRetryDelay.Ticks));
        }
    }

    /// <summary>
    /// One round: sends every unsent group of the assigned use cases, oldest first, until one fails. Returns the
    /// number of changes sent.
    /// </summary>
    public async Task<int> DispatchAsync(CancellationToken cancellationToken)
    {
        await _round.WaitAsync(cancellationToken);
        try
        {
            return await DispatchRoundAsync(cancellationToken);
        }
        finally
        {
            _round.Release();
        }
    }

    private async Task<int> DispatchRoundAsync(CancellationToken cancellationToken)
    {
        var sent = 0;
        // Use cases withdrawn during the round: their groups wait, and so do the ones behind them.
        var withdrawn = new HashSet<Guid>();
        while (!cancellationToken.IsCancellationRequested)
        {
            if (!useCases.Listed)
            {
                // The reader starts over; the round goes on once it knows the use cases again.
                Report(Status.Pending, sent, null, null);
                return sent;
            }

            var assigned = useCases.All.Where(u => !withdrawn.Contains(u)).ToList();
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<BcfMaintDbContext>();
            var unsent = db.Outbox.Where(o => o.SentAt == null && assigned.Contains(o.UseCaseId));
            var rows = await unsent.OrderBy(o => o.Id).Take(ReadSize).ToListAsync(cancellationToken);
            if (rows.Count == 0)
                break;

            var pending = await unsent.CountAsync(cancellationToken);
            Report(pending, sent, null, null);

            // A group must go out whole as one batch: its rows beyond ReadSize, or between the ids of another group
            // whose transaction committed alongside, are read as well. The groups in the order of their first row.
            var keys = rows.Select(o => o.Group).Distinct().ToList();
            var groups = (await db.Outbox.Where(o => o.SentAt == null && keys.Contains(o.Group)).OrderBy(o => o.Id).ToListAsync(cancellationToken))
                .GroupBy(o => o.Group).ToList();

            foreach (var group in groups)
            {
                var messages = group.ToList();
                var useCase = messages[0].UseCaseId;
                var batchId = Guid.NewGuid().ToString("D");
                try
                {
                    var events = messages.Select(m => Read(m) with { BatchId = batchId }).ToList();
                    if (!useCases.Listed)
                    {
                        Report(pending, sent, null, null);
                        return sent;
                    }

                    if (withdrawn.Contains(useCase) || !useCases.Contains(useCase))
                    {
                        withdrawn.Add(useCase);
                        pending -= messages.Count;
                        logger.LogInformation("Outbox group {Group} ({Count} change(s), topic {Topic}) waits: use case {UseCase} is not assigned to bcfMaint.",
                            group.Key, messages.Count, messages[0].TopicGuid, useCase);
                        continue;
                    }

                    await sender.SendAsync(events, new BatchCompleted
                    {
                        UseCaseId = useCase,
                        BatchId = batchId,
                        Mode = BatchMode.Changes,
                    }, cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    foreach (var message in messages)
                    {
                        message.Attempts++;
                        message.LastError = exception.Message;
                    }

                    await db.SaveChangesAsync(CancellationToken.None);
                    logger.LogWarning("Outbox group {Group} ({Count} change(s), topic {Topic}) not sent, attempt {Attempt}: {Reason}",
                        group.Key, messages.Count, messages[0].TopicGuid, messages[0].Attempts, exception.Message);
                    Report(pending, sent, messages[0].Id, exception.Message);
                    return sent;
                }

                var now = clock.GetUtcNow();
                foreach (var message in messages)
                {
                    message.SentAt = now;
                    message.BatchId = batchId;
                    message.Attempts++;
                    message.LastError = null;
                }

                await db.SaveChangesAsync(CancellationToken.None);
                sent += messages.Count;
                pending -= messages.Count;
                Report(pending, sent, null, null);
            }
        }

        Report(0, sent, null, null);
        return sent;
    }

    private void Report(int pending, int sent, long? blockedAt, string? lastError)
    {
        var next = new OutboxStatus(Math.Max(0, pending), sent, blockedAt, lastError);
        if (next == Status)
            return;
        Status = next;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static InboxEvent Read(OutboxMessage message) =>
        GraphJson.DeserializeInbox(message.EventType, message.Payload)
        ?? throw new InvalidOperationException($"Outbox message {message.Id} has the unknown type {message.EventType}.");

    /// <summary>Deletes sent rows older than <see cref="Retention"/>, at most once an hour, after a round.</summary>
    private async Task PurgeAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (now - _lastPurge < TimeSpan.FromHours(1))
            return;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BcfMaintDbContext>();
        if (db.Database.IsRelational())
        {
            var before = now - Retention;
            await db.Outbox.Where(o => o.SentAt != null && o.SentAt < before).ExecuteDeleteAsync(cancellationToken);
        }

        _lastPurge = now;
    }
}

/// <param name="Pending">Changes of the assigned use cases not sent yet.</param>
/// <param name="Sent">Changes sent in the current round, or in the last one once idle.</param>
/// <param name="BlockedAt">The first outbox row of the batch that failed, while it does.</param>
/// <param name="LastError">Why it failed.</param>
public sealed record OutboxStatus(int Pending, int Sent, long? BlockedAt, string? LastError);

/// <summary>
/// The outbox groups of use cases no longer assigned, which the <see cref="OutboxDispatcher"/> holds back:
/// once the use case is deleted, the cleanup of Gaeco.UseCase.Projection drops them. A dropped row counts
/// as done without a batch and keeps the reason.
/// </summary>
public sealed class HeldOutboxGroups(BcfMaintDbContext db, AssignedUseCases useCases, TimeProvider clock, ILogger<HeldOutboxGroups> logger)
    : IUseCaseDataOwner
{
    /// <summary>The use cases with unsent changes that are not assigned; none before the assigned ones are known.</summary>
    public async Task<IReadOnlyCollection<Guid>> HeldUseCasesAsync(CancellationToken cancellationToken)
    {
        if (!useCases.Listed)
            return [];
        var assigned = useCases.All.ToList();
        return await db.Outbox.Where(o => o.SentAt == null && !assigned.Contains(o.UseCaseId))
            .Select(o => o.UseCaseId).Distinct().ToListAsync(cancellationToken);
    }

    /// <summary>Drops the unsent changes of a deleted use case, unless it is assigned again.</summary>
    public async Task ForgetAsync(Guid useCaseId, CancellationToken cancellationToken)
    {
        if (!useCases.Listed || useCases.Contains(useCaseId))
            return;
        var messages = await db.Outbox.Where(o => o.SentAt == null && o.UseCaseId == useCaseId).ToListAsync(cancellationToken);
        if (messages.Count == 0)
            return;

        var now = clock.GetUtcNow();
        var reason = $"Not sent: the use case {useCaseId:D} was deleted.";
        foreach (var message in messages)
        {
            message.SentAt = now;
            message.LastError = reason;
        }

        await db.SaveChangesAsync(cancellationToken);
        logger.LogWarning("Outbox: {Count} change(s) of the deleted use case {UseCase} dropped.", messages.Count, useCaseId);
    }
}
