// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

namespace Gaeco.BcfMaint.Domain.Models;

/// <summary>
/// A BCF project: one per platform building and use case (USEC-001 9.3, BR-06), created by the server.
/// Its topics read and write the graph of that use case.
/// </summary>
public class BcfProject
{
    /// <summary>project_id (string in BCF; a GUID here).</summary>
    public Guid Id { get; set; }

    /// <summary>The use case whose graph holds the building.</summary>
    public Guid UseCaseId { get; set; }

    /// <summary>The platform building node (ibpdi:Building or IfcBuilding) the project belongs to.</summary>
    public Guid BuildingNodeId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Prefix of server_assigned_id, e.g. BCF-HQ.</summary>
    public string IdPrefix { get; set; } = "BCF";

    /// <summary>The last number handed out as server_assigned_id.</summary>
    public int LastNumber { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ModifiedAt { get; set; }
}

public class BcfTopic
{
    public Guid Guid { get; set; }

    public Guid ProjectId { get; set; }

    public string ServerAssignedId { get; set; } = string.Empty;

    /// <summary>Running number within the project (for $orderby server_assigned_id).</summary>
    public int Number { get; set; }

    public string TopicType { get; set; } = string.Empty;

    public string TopicStatus { get; set; } = string.Empty;

    public List<string> ReferenceLinks { get; set; } = [];

    public string Title { get; set; } = string.Empty;

    public string? Priority { get; set; }

    public int? Index { get; set; }

    public List<string> Labels { get; set; } = [];

    public DateTimeOffset CreationDate { get; set; }

    public string CreationAuthor { get; set; } = string.Empty;

    public DateTimeOffset? ModifiedDate { get; set; }

    public string? ModifiedAuthor { get; set; }

    public string? AssignedTo { get; set; }

    public string? Stage { get; set; }

    public string? Description { get; set; }

    public DateTimeOffset? DueDate { get; set; }

    public string? SnippetType { get; set; }

    public bool SnippetIsExternal { get; set; }

    /// <summary>External URL, or the object key of the uploaded snippet in gaeco-s3.</summary>
    public string? SnippetReference { get; set; }

    public string? SnippetReferenceSchema { get; set; }

    public string? SnippetContentType { get; set; }

    /// <summary>The files header (ifc_project, filename, reference, ...).</summary>
    public List<TopicFile> Files { get; set; } = [];

    public List<Guid> RelatedTopics { get; set; } = [];

    /// <summary>Set when the topic went to accepted (BR-08: done only after acceptance).</summary>
    public DateTimeOffset? AcceptedAt { get; set; }

    /// <summary>Set when the topic went to done: the report time = actual time of the activity (9.5).</summary>
    public DateTimeOffset? DoneAt { get; set; }

    public DateTimeOffset? WithdrawnAt { get; set; }

    /// <summary>DELETE marks the topic; nothing is removed (BR-09).</summary>
    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>The graph node the link node is about (element, space, system, building).</summary>
    public Guid? TargetNodeId { get; set; }

    /// <summary>How the target was resolved: ifc_guid, authoring_tool_id, reference_link, building (E3).</summary>
    public string? TargetResolution { get; set; }

    /// <summary>The failure state node set on the target (fault requests), for BR-13.</summary>
    public Guid? StateNodeId { get; set; }

    /// <summary>The IfcTask of the order (written by bcfMaint or found from the maintenance app, A8).</summary>
    public Guid? TaskNodeId { get; set; }

    /// <summary>
    /// Optimistic concurrency: raised with every saved change. A change based on an older read of the topic
    /// fails, so two status changes cannot both pass the status rules and both write graph changes.
    /// </summary>
    public int Version { get; set; }
}

public sealed class TopicFile
{
    public string? IfcProject { get; set; }

    public string? IfcSpatialStructureElement { get; set; }

    public string? Filename { get; set; }

    public DateTimeOffset? Date { get; set; }

    public string? Reference { get; set; }
}

public class BcfComment
{
    public Guid Guid { get; set; }

    public Guid TopicGuid { get; set; }

    public DateTimeOffset Date { get; set; }

    public string Author { get; set; } = string.Empty;

    public string Text { get; set; } = string.Empty;

    public Guid? ViewpointGuid { get; set; }

    public Guid? ReplyToCommentGuid { get; set; }

    public DateTimeOffset? ModifiedDate { get; set; }

    public string? ModifiedAuthor { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>A viewpoint; immutable after creation (BCF 3.0). Geometry and components as stored JSON.</summary>
public class BcfViewpoint
{
    public Guid Guid { get; set; }

    public Guid TopicGuid { get; set; }

    public int? Index { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public string? CreatedBy { get; set; }

    /// <summary>orthogonal_camera, perspective_camera, lines, clipping_planes as JSON.</summary>
    public string? OrthogonalCamera { get; set; }

    public string? PerspectiveCamera { get; set; }

    public string? Lines { get; set; }

    public string? ClippingPlanes { get; set; }

    /// <summary>components (selection, coloring, visibility) as JSON.</summary>
    public string? Components { get; set; }

    /// <summary>jpg | png.</summary>
    public string? SnapshotType { get; set; }

    public string? SnapshotObjectKey { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }

    public List<BcfBitmap> Bitmaps { get; set; } = [];
}

public class BcfBitmap
{
    public Guid Guid { get; set; }

    public Guid ViewpointGuid { get; set; }

    public int Order { get; set; }

    /// <summary>jpg | png.</summary>
    public string BitmapType { get; set; } = "png";

    public string ObjectKey { get; set; } = string.Empty;

    /// <summary>location, normal, up as JSON.</summary>
    public string Placement { get; set; } = "{}";

    public double Height { get; set; }
}

/// <summary>A document of the Document Service (proof documents, 9.5); the binary lies in gaeco-s3.</summary>
public class BcfDocument
{
    public Guid Guid { get; set; }

    public Guid ProjectId { get; set; }

    /// <summary>The topic it was uploaded to (GET topics/{id}/documents lists by it).</summary>
    public Guid? TopicGuid { get; set; }

    public string Filename { get; set; } = string.Empty;

    public string? Description { get; set; }

    public string ContentType { get; set; } = "application/octet-stream";

    public long Size { get; set; }

    public string Bucket { get; set; } = string.Empty;

    public string ObjectKey { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public string? CreatedBy { get; set; }
}

public class BcfDocumentReference
{
    public Guid Guid { get; set; }

    public Guid TopicGuid { get; set; }

    /// <summary>Either <see cref="DocumentGuid"/> or <see cref="Url"/>, never both.</summary>
    public Guid? DocumentGuid { get; set; }

    public string? Url { get; set; }

    public string? Description { get; set; }
}

/// <summary>A topic or comment event (BCF 3.0 events services); one row per change with its actions.</summary>
public class BcfEvent
{
    public long Id { get; set; }

    public Guid ProjectId { get; set; }

    public Guid TopicGuid { get; set; }

    /// <summary>Set for comment events.</summary>
    public Guid? CommentGuid { get; set; }

    public DateTimeOffset Date { get; set; }

    public string Author { get; set; } = string.Empty;

    public List<BcfEventAction> Actions { get; set; } = [];
}

public sealed class BcfEventAction
{
    public string Type { get; set; } = string.Empty;

    public string? Value { get; set; }
}

/// <summary>
/// A graph change waiting to be sent (BR-12, E6). Written in the same transaction as the BCF change;
/// the outbox dispatcher sends the changes of one <see cref="Group"/> as one change batch, in id order,
/// and stamps <see cref="SentAt"/> and <see cref="BatchId"/>.
/// </summary>
public class OutboxMessage
{
    public long Id { get; set; }

    /// <summary>The changes written together: one change batch.</summary>
    public Guid Group { get; set; }

    /// <summary>The use case the changes go to; the same for every row of a group.</summary>
    public Guid UseCaseId { get; set; }

    /// <summary>The <c>ce_type</c> of the inbox event.</summary>
    public string EventType { get; set; } = string.Empty;

    /// <summary>The inbox event as JSON (Gaeco.Graph.Contracts <c>GraphJson</c>), with use case and actor, without batch.</summary>
    public string Payload { get; set; } = string.Empty;

    /// <summary>The topic the change belongs to (for diagnostics).</summary>
    public Guid? TopicGuid { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public int Attempts { get; set; }

    public string? LastError { get; set; }

    public DateTimeOffset? SentAt { get; set; }

    /// <summary>The batch the change was committed in; its <c>BatchApplied</c> on the state topic says it was handled.</summary>
    public string? BatchId { get; set; }
}
