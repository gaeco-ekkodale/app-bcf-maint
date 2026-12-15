// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.Text.Json;
using Gaeco.BcfMaint.Domain.Graph;
using Gaeco.BcfMaint.Domain.Models;
using Gaeco.BcfMaint.Domain.Repositories;
using Gaeco.Graph.Contracts;
using Gaeco.Graph.Projection;
using Microsoft.EntityFrameworkCore;
using GraphNode = Gaeco.Graph.Projection.Entities.ProjectedNode;
using GraphRelation = Gaeco.Graph.Projection.Entities.ProjectedRelation;

namespace Gaeco.BcfMaint.Infrastructure.Repositories;

/// <summary>
/// <see cref="IProjectionRepository"/> over the tables of Gaeco.Graph.Projection: the active nodes of
/// a use case and its visible relations. Nodes whose id is no GUID are no bcfMaint targets and are
/// left out.
/// </summary>
public sealed class ProjectionRepository(IGraphQueries graph, BcfMaintDbContext db) : IProjectionRepository
{
    private IQueryable<GraphNode> Nodes(Guid useCase) => graph.Nodes.Where(n => n.UseCaseId == useCase && n.Status == NodeStatus.Active);

    private IQueryable<GraphRelation> Relations(Guid useCase) => graph.VisibleRelations.Where(r => r.UseCaseId == useCase);

    public async Task<ProjectedNode?> GetNodeAsync(Guid useCase, Guid id, CancellationToken cancellationToken = default)
    {
        var key = Key(id);
        var node = await Nodes(useCase).FirstOrDefaultAsync(n => n.NodeId == key, cancellationToken);
        return node is null ? null : Map(node);
    }

    public async Task<IReadOnlyList<ProjectedNode>> GetNodesAsync(Guid useCase, IEnumerable<Guid> ids, CancellationToken cancellationToken = default)
    {
        var keys = ids.Distinct().Select(Key).ToList();
        return keys.Count == 0 ? [] : MapAll(await Nodes(useCase).Where(n => keys.Contains(n.NodeId)).ToListAsync(cancellationToken));
    }

    public async Task<IReadOnlyList<ProjectedNode>> GetNodesByClassificationAsync(Guid useCase, IEnumerable<string> classifications,
        CancellationToken cancellationToken = default)
    {
        var list = classifications.ToList();
        return MapAll(await Nodes(useCase).Where(n => list.Contains(n.Classification)).ToListAsync(cancellationToken));
    }

    public async Task<IReadOnlyList<ProjectedEdge>> GetEdgesAsync(Guid useCase, string? propertyUri, Guid? subjectId = null, Guid? objectId = null,
        string? subjectClassification = null, CancellationToken cancellationToken = default)
    {
        var query = Relations(useCase);
        var nodes = Nodes(useCase);
        if (subjectClassification is not null)
            query = query.Where(r => nodes.Any(n => n.NodeId == r.Subject && n.Classification == subjectClassification));
        if (propertyUri is not null)
            query = query.Where(r => r.Predicate == propertyUri);
        if (subjectId is { } subject)
        {
            var key = Key(subject);
            query = query.Where(r => r.Subject == key);
        }

        if (objectId is { } @object)
        {
            var key = Key(@object);
            query = query.Where(r => r.Object == key);
        }

        return MapAll(await query.ToListAsync(cancellationToken));
    }

    public async Task<GraphSnapshot> LoadSubgraphAsync(Guid useCase, Guid rootId, IReadOnlyCollection<string> downwardRelations,
        string incomingPropertyUri, int maxDepth, CancellationToken cancellationToken = default)
    {
        var relations = downwardRelations.ToList();
        var reached = new HashSet<string>(StringComparer.Ordinal) { Key(rootId) };
        var edges = new List<GraphRelation>();
        var frontier = new List<string> { Key(rootId) };

        for (var depth = 0; depth < maxDepth && frontier.Count > 0; depth++)
        {
            var current = frontier;
            var next = await Relations(useCase)
                .Where(r => current.Contains(r.Subject) && relations.Contains(r.Predicate))
                .ToListAsync(cancellationToken);
            edges.AddRange(next);
            frontier = [.. next.Select(r => r.Object).Where(reached.Add)];
        }

        var reachedList = reached.ToList();
        var incoming = await Relations(useCase)
            .Where(r => r.Predicate == incomingPropertyUri && reachedList.Contains(r.Object))
            .ToListAsync(cancellationToken);
        edges.AddRange(incoming);

        var nodeIds = reached.Concat(incoming.Select(r => r.Subject)).Distinct().ToList();
        var nodes = await Nodes(useCase).Where(n => nodeIds.Contains(n.NodeId)).ToListAsync(cancellationToken);
        return new GraphSnapshot(MapAll(nodes), MapAll(edges));
    }

    public async Task<(int Nodes, int Edges)> CountAsync(Guid useCase, CancellationToken cancellationToken = default) =>
        (await Nodes(useCase).CountAsync(cancellationToken), await Relations(useCase).CountAsync(cancellationToken));

    /// <summary>
    /// The nodes with a property whose identifier ends in <c>/GlobalId</c> and has this value, as
    /// <see cref="NodeValues.IfcGlobalId"/> reads it.
    /// </summary>
    public async Task<IReadOnlyList<ProjectedNode>> FindByIfcGlobalIdAsync(Guid useCase, string globalId, CancellationToken cancellationToken = default)
    {
        var candidates = await db.Set<GraphNode>()
            .FromSqlInterpolated($"""
                SELECT n.* FROM graph_node n
                WHERE n.use_case_id = {useCase} AND n.status = {NodeStatus.Active}
                  AND EXISTS (SELECT 1 FROM jsonb_each_text(n.property_values) v WHERE v.key LIKE '%/GlobalId' AND v.value = {globalId})
                """)
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        return [.. MapAll(candidates).Where(n => n.IfcGlobalId == globalId)];
    }

    public async Task<IReadOnlyList<ProjectedNode>> AncestorsAsync(Guid useCase, Guid id, IReadOnlyCollection<string> relations, int maxDepth,
        CancellationToken cancellationToken = default)
    {
        var relationList = relations.ToList();
        var reached = new HashSet<string>(StringComparer.Ordinal) { Key(id) };
        var frontier = new List<string> { Key(id) };
        var order = new List<string>();

        for (var depth = 0; depth < maxDepth && frontier.Count > 0; depth++)
        {
            var current = frontier;
            var parents = await Relations(useCase)
                .Where(r => current.Contains(r.Object) && relationList.Contains(r.Predicate))
                .Select(r => r.Subject)
                .ToListAsync(cancellationToken);
            frontier = [.. parents.Where(reached.Add)];
            order.AddRange(frontier);
        }

        var nodes = MapAll(await Nodes(useCase).Where(n => order.Contains(n.NodeId)).ToListAsync(cancellationToken))
            .ToDictionary(n => Key(n.Id));
        return [.. order.Where(nodes.ContainsKey).Select(o => nodes[o])];
    }

    private static string Key(Guid id) => id.ToString("D");

    private static List<ProjectedNode> MapAll(IEnumerable<GraphNode> nodes) =>
        [.. nodes.Select(Map).OfType<ProjectedNode>()];

    private static List<ProjectedEdge> MapAll(IEnumerable<GraphRelation> relations) =>
        [.. relations
            .Where(r => Guid.TryParse(r.Subject, out _) && Guid.TryParse(r.Object, out _))
            .Select(r => new ProjectedEdge { SubjectId = Guid.Parse(r.Subject), PropertyUri = r.Predicate, ObjectId = Guid.Parse(r.Object) })];

    private static ProjectedNode? Map(GraphNode node)
    {
        if (!Guid.TryParse(node.NodeId, out var id))
            return null;

        var values = JsonSerializer.Deserialize<Dictionary<string, string?>>(node.Values) ?? [];
        var properties = values.Where(v => v.Value is not null).ToDictionary(v => v.Key, v => v.Value!, StringComparer.Ordinal);
        return new ProjectedNode
        {
            Id = id,
            ClassificationIdentifier = node.Classification,
            Properties = properties,
            Name = NodeValues.Name(properties),
            IfcGlobalId = NodeValues.IfcGlobalId(properties),
        };
    }
}
