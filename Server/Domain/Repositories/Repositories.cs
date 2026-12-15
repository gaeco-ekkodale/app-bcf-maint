// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.BcfMaint.Domain.Graph;
using Gaeco.BcfMaint.Domain.Models;

namespace Gaeco.BcfMaint.Domain.Repositories;

public interface ICheckpointRepository
{
    Task<IReadOnlyDictionary<(string Topic, int Partition), long>> LoadAsync(
        string consumerGroup, CancellationToken cancellationToken = default);

    Task SaveAsync(string consumerGroup, string topic, int partition, long nextOffset,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// The graph of a use case assigned to bcfMaint, as its state topic shows it: active nodes, and the
/// relations whose two ends are active.
/// </summary>
public interface IProjectionRepository
{
    Task<ProjectedNode?> GetNodeAsync(Guid useCase, Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProjectedNode>> GetNodesAsync(Guid useCase, IEnumerable<Guid> ids, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProjectedNode>> GetNodesByClassificationAsync(Guid useCase, IEnumerable<string> classifications,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Edges with the given property, filtered by subject and/or object when given, and by the
    /// classification of the subject node: <c>mont:isAbout</c> is shared with the AASX shells and the
    /// BACtwin data points, so every bcfMaint query of it names <c>mont:BcfTopicReference</c>.
    /// </summary>
    Task<IReadOnlyList<ProjectedEdge>> GetEdgesAsync(Guid useCase, string? propertyUri, Guid? subjectId = null, Guid? objectId = null,
        string? subjectClassification = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads the part of the graph reachable from <paramref name="rootId"/> along the given relations
    /// (subject to object), plus the edges with <paramref name="incomingPropertyUri"/> pointing at any
    /// reached node and the nodes at their subject end.
    /// </summary>
    Task<GraphSnapshot> LoadSubgraphAsync(Guid useCase, Guid rootId, IReadOnlyCollection<string> downwardRelations,
        string incomingPropertyUri, int maxDepth, CancellationToken cancellationToken = default);

    Task<(int Nodes, int Edges)> CountAsync(Guid useCase, CancellationToken cancellationToken = default);

    /// <summary>The nodes with this IFC GlobalId (ifc_guid of a viewpoint component).</summary>
    Task<IReadOnlyList<ProjectedNode>> FindByIfcGlobalIdAsync(Guid useCase, string globalId, CancellationToken cancellationToken = default);

    /// <summary>The nodes reaching <paramref name="id"/> along the given relations backwards (subject side), up to <paramref name="maxDepth"/>.</summary>
    Task<IReadOnlyList<ProjectedNode>> AncestorsAsync(Guid useCase, Guid id, IReadOnlyCollection<string> relations, int maxDepth,
        CancellationToken cancellationToken = default);
}

public interface IIfcFileRepository
{
    Task UpsertAsync(IfcFile file, CancellationToken cancellationToken = default);

    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<IfcFile>> GetAllAsync(CancellationToken cancellationToken = default);

    /// <summary>The models of a building in a use case.</summary>
    Task<IReadOnlyList<IfcFile>> GetByBuildingAsync(Guid useCase, Guid buildingNodeId, CancellationToken cancellationToken = default);
}
