// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.BcfMaint.Api.Messaging;
using Gaeco.BcfMaint.Api.Options;
using Gaeco.BcfMaint.Api.Services;
using Gaeco.BcfMaint.Events.IfcFiles;
using Microsoft.Extensions.Options;

namespace Gaeco.BcfMaint.Api.Consumers;

/// <summary>
/// The IFC files of the IFC importer (<see cref="IfcFileEvent.Topic"/>, files_information, UC-11),
/// into the table <c>ifc_file</c>. The graph itself comes from Gaeco.Graph.Projection.
/// </summary>
public sealed class IfcFileConsumer(
    ILogger<IfcFileConsumer> logger,
    IServiceProvider serviceProvider,
    IOptions<KafkaOptions> kafkaOptions) : KafkaConsumerBase(logger, serviceProvider, kafkaOptions)
{
    protected override string ConsumerGroup => KafkaOptions.ConsumerGroup("ifc");

    protected override IReadOnlyList<string> Subscriptions { get; } = [IfcFileEvent.Topic];

    protected override async Task ProcessMessage(ConsumedMessage message, CancellationToken cancellationToken)
    {
        using var scope = ServiceProvider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ProjectionService>().ApplyIfcFileAsync(message, cancellationToken);
    }
}
