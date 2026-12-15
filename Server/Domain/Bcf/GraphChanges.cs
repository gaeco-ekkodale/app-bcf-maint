// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.Graph.Contracts;

namespace Gaeco.BcfMaint.Domain.Bcf;

/// <summary>
/// The inbox events the planner states. They carry no use case yet: the outbox writer sets
/// <see cref="InboxEvent.UseCaseId"/> and <see cref="InboxEvent.Actor"/>, the dispatcher the batch.
/// </summary>
public static class GraphChanges
{
    /// <summary>A node with the values bcfMaint states; values not listed stay as they are.</summary>
    public static NodeUpserted Node(Guid id, string classification, Dictionary<string, string?> values) => new()
    {
        UseCaseId = Guid.Empty,
        NodeId = id.ToString("D"),
        Classification = classification,
        Values = values,
    };

    public static RelationUpserted Relation(Guid subject, string predicate, Guid @object) => new()
    {
        UseCaseId = Guid.Empty,
        Subject = subject.ToString("D"),
        Predicate = predicate,
        Object = @object.ToString("D"),
    };

    /// <summary>Withdraws bcfMaint's statement of the relation.</summary>
    public static RelationDeleted RelationDeleted(Guid subject, string predicate, Guid @object) => new()
    {
        UseCaseId = Guid.Empty,
        Subject = subject.ToString("D"),
        Predicate = predicate,
        Object = @object.ToString("D"),
    };
}
