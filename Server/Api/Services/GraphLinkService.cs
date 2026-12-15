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
using System.Text.RegularExpressions;
using Gaeco.BcfMaint.Api.Bcf.Generated;
using Gaeco.BcfMaint.Api.Messaging;
using Gaeco.BcfMaint.Domain.Bcf;
using Gaeco.BcfMaint.Domain.Graph;
using Gaeco.BcfMaint.Domain.Models;
using Gaeco.BcfMaint.Domain.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Gaeco.BcfMaint.Api.Services;

/// <summary>How a topic found its graph object (USEC-001 2.5, BR-04, E3).</summary>
public static class TargetResolution
{
    public const string IfcGuid = "ifc_guid";
    public const string AuthoringToolId = "authoring_tool_id";
    public const string ReferenceLink = "reference_link";
    public const string Building = "building";
}

/// <summary>
/// Writes the graph side of topics through the outbox (BR-05, BR-12): the link node on creation, the
/// failure event and state of faults, the order on acceptance, the activity on done and the cancellation
/// on withdrawal, into the use case of the topic's project. Resolves the graph object from the viewpoint components (ifc_guid = global_id,
/// authoring_tool_id = gaeco node id), the reference links, and falls back to the building (E3).
/// </summary>
public sealed partial class GraphLinkService(
    BcfContext context,
    IProjectionRepository projection,
    MaintenanceGraphPlanner planner,
    GraphVocabulary graph,
    OutboxWriter outbox,
    PublicUrls urls,
    ILogger<GraphLinkService> logger)
{
    private const int Rank = 4;

    /// <summary>Step 2-3: links a new topic and, for faults, writes failure event and state (BR-10).</summary>
    public async Task OnCreatedAsync(BcfProject project, BcfTopic topic, IReadOnlyCollection<Components?> components,
        CancellationToken cancellationToken)
    {
        var (target, resolution) = await ResolveAsync(project, topic, components, cancellationToken);
        topic.TargetNodeId = target.NodeId;
        topic.TargetResolution = resolution;
        if (resolution == TargetResolution.Building)
            logger.LogWarning("Topic {Topic} ({Id}): no element found from viewpoints or reference links; linked to building {Building} (E3).",
                topic.Guid, topic.ServerAssignedId, target.NodeId);

        var link = Link(project, topic);
        var events = new List<Gaeco.Graph.Contracts.InboxEvent>(planner.Link(link, target));

        var type = context.Catalog.Extensions.TopicType.Find(topic.TopicType);
        if (type?.Failure == true)
        {
            var failed = context.Catalog.Extensions.Priority.Find(topic.Priority)?.FailedState == true;
            events.AddRange(planner.Fault(link, target, failed, topic.CreationDate, await OperatingStatesAsync(project.UseCaseId, target.NodeId, cancellationToken)));
            topic.StateNodeId = MaintenanceGraphPlanner.StateNodeId(topic.Guid);
        }

        outbox.Add(project.UseCaseId, events, context.User.Subject, topic.Guid);
    }

    /// <summary>A viewpoint added later can give a building-linked topic its element.</summary>
    public async Task OnViewpointAddedAsync(BcfProject project, BcfTopic topic, Components? components, CancellationToken cancellationToken)
    {
        if (topic.TargetResolution != TargetResolution.Building || topic.TargetNodeId is not { } previous)
            return;
        var (target, resolution) = await ResolveAsync(project, topic, [components], cancellationToken);
        if (resolution == TargetResolution.Building || target.NodeId == previous)
            return;

        topic.TargetNodeId = target.NodeId;
        topic.TargetResolution = resolution;
        outbox.Add(project.UseCaseId, planner.Retarget(topic.Guid, previous, target), context.User.Subject, topic.Guid);
    }

    /// <summary>T3: accepted, done, withdrawn change the graph; the other statuses do not (2.8).</summary>
    public async Task OnStatusChangedAsync(BcfProject project, BcfTopic topic, string? fromCode, string toCode, CancellationToken cancellationToken)
    {
        if (fromCode == toCode || topic.TargetNodeId is not { } targetId)
            return;

        var target = await TargetAsync(project.UseCaseId, targetId, cancellationToken);
        var link = Link(project, topic);
        var type = context.Catalog.Extensions.TopicType.Find(topic.TopicType);
        var ownsOrder = planner.Vocabulary.OrderWriter == OrderWriter.BcfMaint;

        switch (toCode)
        {
            case StatusCode.Accepted when type?.CreatesOrder != false:
                if (ownsOrder)
                {
                    outbox.Add(project.UseCaseId, planner.Accept(link, target), context.User.Subject, topic.Guid);
                    topic.TaskNodeId = MaintenanceGraphPlanner.TaskNodeId(topic.Guid);
                }

                break;

            case StatusCode.Done:
            {
                var proof = await ProofAsync(topic, cancellationToken)
                            ?? throw Bcf.BcfException.BadRequest("Done requires a proof document (BR-08).");
                var task = topic.TaskNodeId ?? await TaskFromGraphAsync(project.UseCaseId, topic, cancellationToken);
                topic.TaskNodeId = task;
                var otherOpenFaults = await OtherOpenFaultsAsync(project, topic, targetId, cancellationToken);
                outbox.Add(project.UseCaseId, planner.Done(link, target, task, ownsOrder && topic.TaskNodeId == MaintenanceGraphPlanner.TaskNodeId(topic.Guid),
                    proof, topic.DoneAt ?? context.Now, topic.StateNodeId, otherOpenFaults), context.User.Subject, topic.Guid);
                break;
            }

            case StatusCode.Withdrawn:
            {
                var task = topic.TaskNodeId ?? await TaskFromGraphAsync(project.UseCaseId, topic, cancellationToken);
                outbox.Add(project.UseCaseId, planner.Withdraw(topic.Guid, task, ownsOrder && task == MaintenanceGraphPlanner.TaskNodeId(topic.Guid)),
                    context.User.Subject, topic.Guid);
                break;
            }
        }
    }

    public TopicLink Link(BcfProject project, BcfTopic topic) =>
        new(topic.Guid, project.Id, topic.ServerAssignedId, urls.BcfApiBaseUrl);

    private async Task<(GraphTarget Target, string Resolution)> ResolveAsync(BcfProject project, BcfTopic topic,
        IReadOnlyCollection<Components?> components, CancellationToken cancellationToken)
    {
        var all = components.Where(c => c is not null).SelectMany(c => (c!.Selection ?? []).AsEnumerable()
                .Concat((c.Coloring ?? []).SelectMany(x => x.Components ?? []))
                .Concat(c.Visibility?.Exceptions ?? []))
            .ToList();

        foreach (var component in all.Where(c => !string.IsNullOrWhiteSpace(c.Ifc_guid)))
        {
            var nodes = await projection.FindByIfcGlobalIdAsync(project.UseCaseId, component.Ifc_guid!, cancellationToken);
            var node = nodes.OrderBy(n => Preference(n.ClassificationIdentifier)).FirstOrDefault();
            if (node is not null)
                return (new GraphTarget(node.Id, node.ClassificationIdentifier), TargetResolution.IfcGuid);
        }

        foreach (var component in all.Where(c => !string.IsNullOrWhiteSpace(c.Authoring_tool_id)))
        {
            if (Guid.TryParse(component.Authoring_tool_id, out var id) && await projection.GetNodeAsync(project.UseCaseId, id, cancellationToken) is { } node)
                return (new GraphTarget(node.Id, node.ClassificationIdentifier), TargetResolution.AuthoringToolId);
        }

        foreach (var reference in topic.ReferenceLinks)
        {
            foreach (Match match in GuidPattern().Matches(reference))
            {
                if (Guid.TryParse(match.Value, out var id) && await projection.GetNodeAsync(project.UseCaseId, id, cancellationToken) is { } node)
                    return (new GraphTarget(node.Id, node.ClassificationIdentifier), TargetResolution.ReferenceLink);
            }
        }

        return (await TargetAsync(project.UseCaseId, project.BuildingNodeId, cancellationToken), TargetResolution.Building);
    }

    /// <summary>Elements before spaces before systems before buildings when one GlobalId hits several nodes.</summary>
    private int Preference(string classification) =>
        graph.SpatialClasses.Contains(classification) ? 2
        : graph.SystemClasses.Contains(classification) ? 1
        : graph.IsBuilding(classification) ? 3
        : 0;

    private async Task<GraphTarget> TargetAsync(Guid useCase, Guid nodeId, CancellationToken cancellationToken)
    {
        var node = await projection.GetNodeAsync(useCase, nodeId, cancellationToken);
        return new GraphTarget(nodeId, node?.ClassificationIdentifier ?? graph.BuildingClasses.First());
    }

    private async Task<IReadOnlyList<Guid>> OperatingStatesAsync(Guid useCase, Guid target, CancellationToken cancellationToken)
    {
        var edges = await projection.GetEdgesAsync(useCase, planner.Vocabulary.HasMaintenanceState, subjectId: target, cancellationToken: cancellationToken);
        if (edges.Count == 0)
            return [];
        var states = await projection.GetNodesAsync(useCase, edges.Select(e => e.ObjectId), cancellationToken);
        return [.. states.Where(s => s.ClassificationIdentifier == planner.Vocabulary.OperatingStateClass).Select(s => s.Id)];
    }

    /// <summary>A8: the IfcTask a maintenance app linked from the link node via blink:requests.</summary>
    private async Task<Guid?> TaskFromGraphAsync(Guid useCase, BcfTopic topic, CancellationToken cancellationToken)
    {
        var edges = await projection.GetEdgesAsync(useCase, planner.Vocabulary.Requests, subjectId: BcfVocabulary.TopicNodeId(topic.Guid),
            cancellationToken: cancellationToken);
        return edges.Count > 0 ? edges[0].ObjectId : null;
    }

    /// <summary>BR-13: another fault request on the same object of the same use case that is still open.</summary>
    private async Task<bool> OtherOpenFaultsAsync(BcfProject project, BcfTopic topic, Guid target, CancellationToken cancellationToken)
    {
        var faultTypes = context.Catalog.Extensions.TopicType.Items.Where(i => i.Failure).SelectMany(i => new[] { i.Label, i.Code }).ToList();
        var openStatuses = context.Catalog.Extensions.TopicStatus.Items.Where(i => i.Open).SelectMany(i => new[] { i.Label, i.Code }).ToList();
        return await context.Db.Topics.AnyAsync(t => t.Guid != topic.Guid
                                                     && t.DeletedAt == null
                                                     && t.TargetNodeId == target
                                                     && context.Db.Projects.Any(p => p.Id == t.ProjectId && p.UseCaseId == project.UseCaseId)
                                                     && faultTypes.Contains(t.TopicType)
                                                     && openStatuses.Contains(t.TopicStatus), cancellationToken);
    }

    /// <summary>The newest proof document of the topic (9.5, <see cref="BcfContext.ProofDocuments"/>).</summary>
    private async Task<ProofDocument?> ProofAsync(BcfTopic topic, CancellationToken cancellationToken)
    {
        var document = await context.ProofDocuments()
            .Where(d => d.TopicGuid == topic.Guid)
            .OrderByDescending(d => d.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        return document is null ? null : new ProofDocument(document.Guid, document.Filename, document.Bucket, document.ObjectKey, document.ContentType);
    }

    public static Components? ReadComponents(string? json) =>
        string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<Components>(json, BcfJson.Options);

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidPattern();
}
