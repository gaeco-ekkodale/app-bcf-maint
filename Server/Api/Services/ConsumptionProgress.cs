// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.BcfMaint.Api.Hubs;
using Gaeco.BcfMaint.Api.Messaging;
using Gaeco.Graph.Projection;

namespace Gaeco.BcfMaint.Api.Services;

/// <summary>The progress of the graph bcfMaint reads and of the graph changes it sends.</summary>
public sealed class ConsumptionProgress(IGraphProjectionProgress graph, OutboxDispatcher outbox)
{
    /// <summary>Raised after a stream changed, on the thread that changed it: a handler returns at once and does not throw.</summary>
    public event EventHandler? Changed
    {
        add
        {
            graph.Changed += value;
            outbox.Changed += value;
        }
        remove
        {
            graph.Changed -= value;
            outbox.Changed -= value;
        }
    }

    /// <summary>The current state of each stream.</summary>
    public IReadOnlyList<ConsumptionProgressDto> Snapshot()
    {
        var reading = graph.Current;
        var sending = outbox.Status;
        return
        [
            new("graph", reading.Pending, reading.Topics.Values.Sum(t => t.Position), null, Retrying: false, Rereading: reading.Rebuilding),
            new("requests", sending.Pending, sending.Sent, null, Retrying: sending.BlockedAt is not null),
        ];
    }
}
