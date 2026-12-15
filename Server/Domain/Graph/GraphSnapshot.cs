// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.BcfMaint.Domain.Models;

namespace Gaeco.BcfMaint.Domain.Graph;

/// <summary>An in-memory excerpt of the projection, enough to derive a building tree.</summary>
public sealed class GraphSnapshot
{
    private readonly ILookup<Guid, ProjectedEdge> _outgoing;
    private readonly ILookup<Guid, ProjectedEdge> _incoming;

    public GraphSnapshot(IEnumerable<ProjectedNode> nodes, IEnumerable<ProjectedEdge> edges)
    {
        Nodes = nodes.GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First());
        Edges = edges
            .GroupBy(e => (e.SubjectId, e.PropertyUri, e.ObjectId))
            .Select(g => g.First())
            .ToList();
        _outgoing = Edges.ToLookup(e => e.SubjectId);
        _incoming = Edges.ToLookup(e => e.ObjectId);
    }

    public IReadOnlyDictionary<Guid, ProjectedNode> Nodes { get; }

    public IReadOnlyList<ProjectedEdge> Edges { get; }

    public IEnumerable<ProjectedEdge> Outgoing(Guid id, string propertyUri) =>
        _outgoing[id].Where(e => e.PropertyUri == propertyUri);

    public IEnumerable<ProjectedEdge> Incoming(Guid id, string propertyUri) =>
        _incoming[id].Where(e => e.PropertyUri == propertyUri);

    public ProjectedNode? Node(Guid id) => Nodes.GetValueOrDefault(id);
}
