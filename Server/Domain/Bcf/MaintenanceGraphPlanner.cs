// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.Globalization;
using Gaeco.Graph.Contracts;

namespace Gaeco.BcfMaint.Domain.Bcf;

/// <summary>The graph object a topic is about (element, space, system, building or 223P equipment).</summary>
public sealed record GraphTarget(Guid NodeId, string Classification);

/// <summary>What the link node says about the topic (USEC-001 6.2). No status, comment or person (BR-01, BR-11).</summary>
public sealed record TopicLink(Guid TopicGuid, Guid ProjectId, string ServerAssignedId, string ApiBaseUrl, string BcfVersion = "3.0");

/// <summary>The proof document of a done report (9.5).</summary>
public sealed record ProofDocument(Guid DocumentGuid, string Filename, string Bucket, string ObjectKey, string MediaType);

/// <summary>
/// Turns topic changes into inbox events (USEC-001 2.6, 2.8), sent as one change batch each. Pure and
/// deterministic: every node id is UUIDv5 over the topic guid plus a role, so planning the same change
/// twice yields the same events and the router upserts instead of duplicating (E4, BR-03, BR-08). Nothing
/// is withdrawn except relations that a state change replaces (BR-09).
/// </summary>
public sealed class MaintenanceGraphPlanner(MaintenanceVocabulary vocabulary)
{
    public const string RoleFailureEvent = "failure-event";
    public const string RoleState = "state";
    public const string RoleTask = "task";
    public const string RoleOrder = "order";
    public const string RoleActivity = "activity";
    public const string RoleOperatingState = "operating-state";

    public MaintenanceVocabulary Vocabulary => vocabulary;

    /// <summary>Step 3 / A2 / A3: the link node and its mont:isAbout to the target.</summary>
    public IReadOnlyList<InboxEvent> Link(TopicLink link, GraphTarget target)
    {
        var node = BcfVocabulary.TopicNodeId(link.TopicGuid);
        return
        [
            GraphChanges.Node(node, BcfVocabulary.TopicReference, new Dictionary<string, string?>
            {
                [BcfVocabulary.TopicName] = link.ServerAssignedId,
                [BcfVocabulary.ApiBaseUrl] = link.ApiBaseUrl,
                [BcfVocabulary.BcfVersion] = link.BcfVersion,
                [BcfVocabulary.ProjectId] = link.ProjectId.ToString("D"),
                [BcfVocabulary.TopicGuid] = link.TopicGuid.ToString("D"),
                [BcfVocabulary.ServerAssignedId] = link.ServerAssignedId,
            }),
            GraphChanges.Relation(node, BcfVocabulary.IsAbout, target.NodeId),
        ];
    }

    /// <summary>The link moved to a better target (e.g. a viewpoint added after a building fallback).</summary>
    public IReadOnlyList<InboxEvent> Retarget(Guid topicGuid, Guid previousTarget, GraphTarget target)
    {
        var node = BcfVocabulary.TopicNodeId(topicGuid);
        return
        [
            GraphChanges.RelationDeleted(node, BcfVocabulary.IsAbout, previousTarget),
            GraphChanges.Relation(node, BcfVocabulary.IsAbout, target.NodeId),
        ];
    }

    /// <summary>
    /// BR-10: a fault request creates a maint:FailureEvent and a failed or degraded state on the target.
    /// <paramref name="operatingStates"/>: operating states currently on the target, replaced by the new state.
    /// </summary>
    public IReadOnlyList<InboxEvent> Fault(TopicLink link, GraphTarget target, bool failed, DateTimeOffset reportedAt,
        IEnumerable<Guid> operatingStates)
    {
        var eventNode = BcfVocabulary.DerivedNodeId(link.TopicGuid, RoleFailureEvent);
        var stateNode = BcfVocabulary.DerivedNodeId(link.TopicGuid, RoleState);
        var stateClass = failed ? vocabulary.FailedStateClass : vocabulary.DegradedStateClass;

        var events = new List<InboxEvent>();
        events.AddRange(operatingStates.Select(o => GraphChanges.RelationDeleted(target.NodeId, vocabulary.HasMaintenanceState, o)));
        events.Add(GraphChanges.Node(eventNode, vocabulary.FailureEventClass, new Dictionary<string, string?>
        {
            [vocabulary.EventName] = $"Störung {link.ServerAssignedId}",
            [vocabulary.EventOccurredAt] = Timestamp(reportedAt),
        }));
        events.Add(GraphChanges.Node(stateNode, stateClass, new Dictionary<string, string?>
        {
            [vocabulary.StateName] = $"{(failed ? "Ausgefallen" : "Beeinträchtigt")} ({link.ServerAssignedId})",
        }));
        events.Add(GraphChanges.Relation(eventNode, vocabulary.HasParticipant, target.NodeId));
        events.Add(GraphChanges.Relation(eventNode, vocabulary.Initiates, stateNode));
        events.Add(GraphChanges.Relation(target.NodeId, vocabulary.HasMaintenanceState, stateNode));
        return events;
    }

    /// <summary>
    /// Step 5 / BR-03: acceptance creates exactly one IfcTask + IfcProjectOrder (typed
    /// maint:MaintenanceWorkOrderRecord via its class) and blink:requests from the link node.
    /// </summary>
    public IReadOnlyList<InboxEvent> Accept(TopicLink link, GraphTarget target)
    {
        var linkNode = BcfVocabulary.TopicNodeId(link.TopicGuid);
        var task = TaskNodeId(link.TopicGuid);
        var order = BcfVocabulary.DerivedNodeId(link.TopicGuid, RoleOrder);
        return
        [
            GraphChanges.Node(task, vocabulary.TaskClass, new Dictionary<string, string?>
            {
                [vocabulary.IfcName] = $"Wartung {link.ServerAssignedId}",
                [vocabulary.IfcIdentification] = link.ServerAssignedId,
                [vocabulary.IfcStatus] = vocabulary.StatusAccepted,
            }),
            GraphChanges.Node(order, vocabulary.ProjectOrderClass, new Dictionary<string, string?>
            {
                [vocabulary.IfcName] = $"Wartungsauftrag {link.ServerAssignedId}",
                [vocabulary.IfcIdentification] = link.ServerAssignedId,
                [vocabulary.IfcStatus] = vocabulary.StatusAccepted,
            }),
            GraphChanges.Relation(task, vocabulary.HasAssignedElement, target.NodeId),
            GraphChanges.Relation(order, vocabulary.HasProjectOrderAssignment, task),
            GraphChanges.Relation(linkNode, vocabulary.Requests, task),
        ];
    }

    /// <summary>
    /// Step 8 / BR-08 / BR-13: exactly one maint:MaintenanceActivity with the report time, blink:realizedBy
    /// from the IfcTask, the proof as mont:BcfDocument isAbout the activity, and the state back to
    /// maint:OperatingState when no other open fault request is on the target.
    /// </summary>
    /// <param name="task">The IfcTask of the order; null when none is known (maintenance app did not write one yet).</param>
    /// <param name="ownState">The failure state this topic set, removed from the target.</param>
    /// <param name="otherOpenFaults">Another open fault request on the same target keeps it failed.</param>
    public IReadOnlyList<InboxEvent> Done(TopicLink link, GraphTarget target, Guid? task, bool ownsOrder, ProofDocument proof,
        DateTimeOffset reportedAt, Guid? ownState, bool otherOpenFaults)
    {
        var activity = BcfVocabulary.DerivedNodeId(link.TopicGuid, RoleActivity);
        var proofNode = BcfVocabulary.DocumentNodeId(proof.DocumentGuid);

        var events = new List<InboxEvent>
        {
            GraphChanges.Node(activity, vocabulary.MaintenanceActivityClass, new Dictionary<string, string?>
            {
                [vocabulary.ActivityName] = $"Wartung {link.ServerAssignedId}",
                [vocabulary.ActivityOccurredAt] = Timestamp(reportedAt),
            }),
            GraphChanges.Relation(activity, vocabulary.HasParticipant, target.NodeId),
            GraphChanges.Node(proofNode, BcfVocabulary.Document, new Dictionary<string, string?>
            {
                [BcfVocabulary.DocumentName] = proof.Filename,
                [BcfVocabulary.DocumentBucket] = proof.Bucket,
                [BcfVocabulary.DocumentObjectKey] = proof.ObjectKey,
                [BcfVocabulary.DocumentMediaType] = proof.MediaType,
                [BcfVocabulary.DocumentGuid] = proof.DocumentGuid.ToString("D"),
            }),
            GraphChanges.Relation(proofNode, BcfVocabulary.IsAbout, activity),
        };

        if (task is { } taskNode)
        {
            events.Add(GraphChanges.Relation(taskNode, vocabulary.RealizedBy, activity));
            if (ownsOrder)
            {
                events.Add(StatusUpdate(taskNode, vocabulary.TaskClass, vocabulary.StatusCompleted));
                events.Add(StatusUpdate(BcfVocabulary.DerivedNodeId(link.TopicGuid, RoleOrder), vocabulary.ProjectOrderClass, vocabulary.StatusCompleted));
            }
        }

        if (ownState is { } state)
            events.Add(GraphChanges.RelationDeleted(target.NodeId, vocabulary.HasMaintenanceState, state));

        if (!otherOpenFaults)
        {
            var operating = BcfVocabulary.DerivedNodeId(link.TopicGuid, RoleOperatingState);
            events.Add(GraphChanges.Node(operating, vocabulary.OperatingStateClass, new Dictionary<string, string?>
            {
                [vocabulary.StateName] = $"In Betrieb ({link.ServerAssignedId})",
            }));
            events.Add(GraphChanges.Relation(activity, vocabulary.Initiates, operating));
            events.Add(GraphChanges.Relation(target.NodeId, vocabulary.HasMaintenanceState, operating));
        }

        return events;
    }

    /// <summary>BR-09: withdrawal marks IfcTask and IfcProjectOrder as cancelled; nothing is deleted.</summary>
    public IReadOnlyList<InboxEvent> Withdraw(Guid topicGuid, Guid? task, bool ownsOrder)
    {
        if (task is not { } taskNode)
            return [];

        var events = new List<InboxEvent> { StatusUpdate(taskNode, vocabulary.TaskClass, vocabulary.StatusCancelled) };
        if (ownsOrder)
            events.Add(StatusUpdate(BcfVocabulary.DerivedNodeId(topicGuid, RoleOrder), vocabulary.ProjectOrderClass, vocabulary.StatusCancelled));
        return events;
    }

    public static Guid TaskNodeId(Guid topicGuid) => BcfVocabulary.DerivedNodeId(topicGuid, RoleTask);

    public static Guid StateNodeId(Guid topicGuid) => BcfVocabulary.DerivedNodeId(topicGuid, RoleState);

    /// <summary>A change of the status only: the values not listed stay as they are.</summary>
    private NodeUpserted StatusUpdate(Guid node, string classification, string status) =>
        GraphChanges.Node(node, classification, new Dictionary<string, string?> { [vocabulary.IfcStatus] = status });

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
