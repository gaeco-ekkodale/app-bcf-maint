// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.Text.Json.Serialization;
using Gaeco.BcfMaint.Api.Bcf;
using Gaeco.BcfMaint.Api.Bcf.Generated;
using Gaeco.BcfMaint.Api.Consumers;
using Gaeco.BcfMaint.Api.Messaging;
using Gaeco.BcfMaint.Api.Services;
using Gaeco.BcfMaint.Domain.Bcf;
using Gaeco.BcfMaint.Domain.Repositories;
using Gaeco.Graph.Projection;
using Gaeco.UseCase.Projection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Gaeco.BcfMaint.Api.Controllers;

/// <summary>Fault report from the node viewer (5.1 steps 1-2, PBI 9997).</summary>
public sealed record FaultReport(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("topic_type")] string? TopicType,
    [property: JsonPropertyName("labels")] List<string>? Labels,
    [property: JsonPropertyName("priority")] string? Priority,
    [property: JsonPropertyName("stage")] string? Stage,
    [property: JsonPropertyName("node_id")] Guid? NodeId,
    [property: JsonPropertyName("ifc_guid")] string? IfcGuid,
    [property: JsonPropertyName("perspective_camera")] Perspective_camera? PerspectiveCamera,
    [property: JsonPropertyName("orthogonal_camera")] Orthogonal_camera? OrthogonalCamera,
    [property: JsonPropertyName("snapshot_png_base64")] string? SnapshotPngBase64);

public sealed record StatusChange(
    [property: JsonPropertyName("topic_status")] string TopicStatus,
    [property: JsonPropertyName("comment")] string? Comment);

public sealed record NodeContext(
    [property: JsonPropertyName("node_id")] Guid NodeId,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("classification")] string Classification,
    [property: JsonPropertyName("ifc_global_id")] string? IfcGlobalId,
    [property: JsonPropertyName("project_id")] string? ProjectId,
    [property: JsonPropertyName("project_name")] string? ProjectName,
    [property: JsonPropertyName("use_case_id")] Guid UseCaseId);

/// <summary>A use case assigned to bcfMaint; the name is null while the use case projection has none.</summary>
public sealed record AssignedUseCase(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("name")] string? Name);

public sealed record NodeTicket(
    [property: JsonPropertyName("use_case_id")] Guid UseCaseId,
    [property: JsonPropertyName("project_id")] string ProjectId,
    [property: JsonPropertyName("topic")] Topic_GET Topic,
    [property: JsonPropertyName("status_code")] string? StatusCode,
    [property: JsonPropertyName("target_resolution")] string? TargetResolution);

/// <summary>
/// The app API of the MFE and the node viewer (<c>/api/...</c>). External BCF clients use the BCF API;
/// this adds what the BCF API has no place for: the combined fault report with viewpoint, the status change
/// with comment (BR-09), tickets per graph node, the assigned use cases, the catalog with codes and service status.
/// A node is looked up in the use case the caller names (<c>use_case</c>), or in the first assigned use case that has it.
/// </summary>
[ApiController]
[Authorize]
[Route("api")]
[ServiceFilter(typeof(BcfErrorFilter))]
public sealed class AppController(
    BcfContext context,
    ProjectService projects,
    TopicService topics,
    ViewpointService viewpoints,
    DocumentService documents,
    IProjectionRepository projection,
    AssignedUseCases useCases,
    Domain.Graph.GraphVocabulary graph,
    IServiceProvider services) : ControllerBase
{
    /// <summary>How long a request waits for the assigned use cases after a start before it answers 503.</summary>
    private static readonly TimeSpan ListedWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// A camera for a report without one (the IFClite embed only reports azimuth/elevation, no BCF camera).
    /// BCF 3.0 requires a camera for a viewpoint with components; this neutral top view keeps the
    /// ifc_guid component in a valid viewpoint for external BCF clients, which zoom to the selection.
    /// </summary>
    internal static Perspective_camera NeutralCamera() => new()
    {
        Camera_view_point = new Point { X = 0, Y = 0, Z = 50 },
        Camera_direction = new Direction { X = 0, Y = 0, Z = -1 },
        Camera_up_vector = new Direction { X = 0, Y = 1, Z = 0 },
        Field_of_view = 60,
        Aspect_ratio = 1.5,
    };

    /// <summary>
    /// The use cases assigned to bcfMaint, by name: the only ones it shows and writes to. Waits a moment
    /// after a start until they are known, then 503.
    /// </summary>
    [HttpGet("use-cases")]
    public async Task<ActionResult<IReadOnlyList<AssignedUseCase>>> UseCases(CancellationToken cancellationToken)
    {
        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            wait.CancelAfter(ListedWait);
            try
            {
                await useCases.WaitListedAsync(wait.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
            }
        }

        useCases.RequireListed();
        var assigned = useCases.All.ToList();
        var names = (await services.GetRequiredService<IUseCaseCatalog>().GetUseCasesAsync(assigned, cancellationToken))
            .ToDictionary(u => u.UseCaseId, u => u.Name);
        return assigned
            .Select(id => new AssignedUseCase(id, names.GetValueOrDefault(id)))
            .OrderBy(u => u.Name ?? u.Id.ToString("D"), StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>The BCF projects (buildings) of an assigned use case.</summary>
    [HttpGet("use-cases/{useCaseId:guid}/projects")]
    public async Task<ActionResult<IReadOnlyList<Project_GET>>> ProjectsOfUseCase(Guid useCaseId, CancellationToken cancellationToken)
    {
        RequireAssigned(useCaseId);
        return Ok(await projects.ListAsync(includeAuthorization: true, useCaseId, cancellationToken));
    }

    /// <summary>The node, its IFC GlobalId and the BCF project of its building (node viewer, PBI 9997/9999).</summary>
    [HttpGet("nodes/{nodeId:guid}/context")]
    public async Task<ActionResult<NodeContext>> NodeContextOf(Guid nodeId, [FromQuery(Name = "use_case")] Guid? useCase,
        CancellationToken cancellationToken)
    {
        Domain.Models.ProjectedNode? node = null;
        var nodeUseCase = Guid.Empty;
        foreach (var candidate in Candidates(useCase))
        {
            node = await projection.GetNodeAsync(candidate, nodeId, cancellationToken);
            nodeUseCase = candidate;
            if (node is not null)
                break;
        }

        if (node is null)
            throw BcfException.NotFound($"Node '{nodeId}' is not in the graph of a use case assigned to bcfMaint.");

        await projects.SyncWithBuildingsAsync(cancellationToken);
        var buildings = await context.Db.Projects.AsNoTracking().Where(p => p.UseCaseId == nodeUseCase)
            .ToDictionaryAsync(p => p.BuildingNodeId, cancellationToken);

        Domain.Models.BcfProject? project = buildings.GetValueOrDefault(nodeId);
        if (project is null)
        {
            var relations = new List<string>(graph.BuildingToModelRelations) { graph.AggregatesRelation, graph.ContainsElementRelation };
            relations.AddRange(graph.SystemRelations);
            var ancestors = await projection.AncestorsAsync(nodeUseCase, nodeId, relations, maxDepth: 12, cancellationToken);
            project = ancestors.Select(a => buildings.GetValueOrDefault(a.Id)).FirstOrDefault(p => p is not null);
        }

        return new NodeContext(node.Id, node.Name, node.ClassificationIdentifier, node.IfcGlobalId, project?.Id.ToString("D"), project?.Name,
            nodeUseCase);
    }

    /// <summary>
    /// The state of the service: <c>ok</c>, or <c>degraded</c> while the graph cannot be read, the changes cannot be sent
    /// or a partition is stuck on a failing message.
    /// Counts, partition positions and error texts only for roles that may update the project (operators); the
    /// errors themselves are in the log.
    /// </summary>
    [HttpGet("status")]
    [AllowAnonymous]
    public async Task<IActionResult> Status(CancellationToken cancellationToken)
    {
        var graph = services.GetRequiredService<IGraphProjectionProgress>().Current;
        var dispatcher = services.GetRequiredService<OutboxDispatcher>();
        var files = services.GetService<IfcFileConsumer>()?.Status;
        // A partition retrying a failing message is stuck as well; anonymous callers see that an error exists.
        var stuck = files?.Values.Any(v => v.StartsWith("retrying@", StringComparison.Ordinal)) == true;
        var status = graph.LastError is null && dispatcher.Status.LastError is null && !stuck ? "ok" : "degraded";
        // An anonymous caller carries the default role, which may be configured as operator.
        if (User.Identity?.IsAuthenticated != true || !context.MayProject(BcfActions.Update))
            return Ok(new { status });

        var assigned = graph.UseCases.ToList();
        var (nodes, edges) = (0, 0);
        foreach (var useCase in graph.UseCases)
        {
            var count = await projection.CountAsync(useCase, cancellationToken);
            nodes += count.Nodes;
            edges += count.Edges;
        }

        return Ok(new
        {
            status,
            projection = new
            {
                use_cases = graph.UseCases, listed = graph.Listed, nodes, edges, caught_up = graph.CaughtUp, pending = graph.Pending,
                last_error = graph.LastError,
            },
            ifc_files = files,
            outbox = new
            {
                pending = await context.Db.Outbox.CountAsync(o => o.SentAt == null, cancellationToken),
                // Not sent while their use case is not assigned; dropped once it is deleted.
                held = graph.Listed ? await context.Db.Outbox.CountAsync(o => o.SentAt == null && !assigned.Contains(o.UseCaseId), cancellationToken) : 0,
                last_error = dispatcher.Status.LastError,
            },
        });
    }

    /// <summary>The catalog with codes, for the MFE and the extensions review of administrators (PBI 9986).</summary>
    [HttpGet("catalog")]
    public IActionResult Catalog() => Ok(new
    {
        version = context.Catalog.Version,
        extensions = context.Catalog.Extensions,
        role = context.User.Role,
        roles = context.Catalog.Roles,
        user = context.User,
    });

    [HttpGet("projects/by-building/{buildingNodeId:guid}")]
    public async Task<ActionResult<Project_GET>> ProjectOfBuilding(Guid buildingNodeId, [FromQuery(Name = "use_case")] Guid? useCase,
        CancellationToken cancellationToken)
    {
        var candidates = Candidates(useCase);
        await projects.SyncWithBuildingsAsync(cancellationToken);
        var project = await context.Db.Projects.AsNoTracking()
                          .Where(p => p.BuildingNodeId == buildingNodeId && candidates.Contains(p.UseCaseId))
                          .OrderBy(p => p.Name)
                          .FirstOrDefaultAsync(cancellationToken)
                      ?? throw BcfException.NotFound($"No BCF project for building '{buildingNodeId}'.");
        return await projects.GetAsync(project.Id.ToString(), includeAuthorization: true, cancellationToken);
    }

    /// <summary>
    /// Elements, spaces and systems of the building of a project, for the report form of the app (PBI 9997):
    /// name, classification or GlobalId contains <paramref name="q"/>; at most 50.
    /// </summary>
    [HttpGet("projects/{projectId}/elements")]
    public async Task<ActionResult<IReadOnlyList<NodeContext>>> Elements(string projectId, [FromQuery] string? q, CancellationToken cancellationToken)
    {
        var project = await context.ProjectAsync(projectId, cancellationToken);
        var relations = new List<string>(graph.BuildingToModelRelations) { graph.AggregatesRelation, graph.ContainsElementRelation };
        relations.AddRange(graph.SystemRelations);
        var subgraph = await projection.LoadSubgraphAsync(project.UseCaseId, project.BuildingNodeId, relations, Domain.Bcf.BcfVocabulary.IsAbout, maxDepth: 10, cancellationToken);
        var hidden = new HashSet<string>(graph.NonElementClasses) { graph.IfcProjectClass, graph.IfcSiteClass };
        var term = q?.Trim() ?? string.Empty;
        var matches = subgraph.Nodes.Values
            .Where(n => n.Id != project.BuildingNodeId && !hidden.Contains(n.ClassificationIdentifier) && !graph.IsBuilding(n.ClassificationIdentifier)
                        && n.ClassificationIdentifier.StartsWith("https://identifier.buildingsmart.org/", StringComparison.Ordinal))
            .Where(n => term.Length == 0
                        || (n.Name?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                        || Domain.Graph.NodeValues.LocalName(n.ClassificationIdentifier).Contains(term, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(n.IfcGlobalId, term, StringComparison.Ordinal))
            .OrderBy(n => Domain.Graph.NodeValues.LocalName(n.ClassificationIdentifier), StringComparer.Ordinal)
            .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .Take(50)
            .Select(n => new NodeContext(n.Id, n.Name, n.ClassificationIdentifier, n.IfcGlobalId, project.Id.ToString("D"), project.Name,
                project.UseCaseId))
            .ToList();
        return matches;
    }

    /// <summary>The requests linked to a graph node in the assigned use cases, or in <c>use_case</c> (node viewer tab Tickets, PBI 9999).</summary>
    [HttpGet("nodes/{nodeId:guid}/topics")]
    public async Task<ActionResult<IReadOnlyList<NodeTicket>>> NodeTopics(Guid nodeId, [FromQuery(Name = "use_case")] Guid? useCase,
        CancellationToken cancellationToken)
    {
        var candidates = Candidates(useCase);
        var linked = await (
                from t in context.Db.Topics.AsNoTracking()
                join p in context.Db.Projects.AsNoTracking() on t.ProjectId equals p.Id
                where t.DeletedAt == null && t.TargetNodeId == nodeId && candidates.Contains(p.UseCaseId)
                orderby t.CreationDate descending
                select new { Topic = t, p.UseCaseId })
            .ToListAsync(cancellationToken);
        return Ok(linked.Select(l => new NodeTicket(l.UseCaseId, l.Topic.ProjectId.ToString("D"),
            topics.ToDto(l.Topic, includeAuthorization: false, hasProof: false),
            context.Catalog.Extensions.TopicStatus.Find(l.Topic.TopicStatus)?.Code, l.Topic.TargetResolution)).ToList());
    }

    /// <summary>
    /// 5.1 step 2: the topic with a viewpoint (camera, snapshot, component with ifc_guid or, without IFC,
    /// authoring_tool_id = node id and originating_system gaeco, A4) in one transaction, so the link node
    /// gets the element at once.
    /// </summary>
    [HttpPost("projects/{projectId}/reports")]
    public async Task<ActionResult<Topic_GET>> Report(string projectId, FaultReport report, CancellationToken cancellationToken)
    {
        var project = await context.ProjectAsync(projectId, cancellationToken);
        var extensions = context.Catalog.Extensions;
        var defaultType = extensions.TopicType.Items.First(i => i.Failure).Label;
        var operation = extensions.Stage.ByCode("operation")?.Label;

        var body = new Topic_POST
        {
            Title = report.Title,
            Description = report.Description,
            Topic_type = report.TopicType ?? defaultType,
            Labels = report.Labels ?? [],
            Priority = report.Priority,
            Stage = report.Stage ?? operation,
            Reference_links = report.NodeId is { } node ? [$"urn:gaeco:node:{node:D}"] : [],
        };

        var component = new Component
        {
            Ifc_guid = string.IsNullOrWhiteSpace(report.IfcGuid) ? null : report.IfcGuid,
            Authoring_tool_id = string.IsNullOrWhiteSpace(report.IfcGuid) ? report.NodeId?.ToString("D") : null,
            Originating_system = string.IsNullOrWhiteSpace(report.IfcGuid) ? "gaeco" : null,
        };
        var hasComponent = component.Ifc_guid is not null || component.Authoring_tool_id is not null;
        var snapshot = Snapshot(report.SnapshotPngBase64);
        var perspective = report.PerspectiveCamera ?? (report.OrthogonalCamera is null && component.Ifc_guid is not null ? NeutralCamera() : null);
        var hasCamera = perspective is not null || report.OrthogonalCamera is not null;

        var created = await topics.CreateAsync(BcfContext.SupportedVersion, projectId, body, cancellationToken, async topic =>
        {
            if (!hasCamera && snapshot is null)
            {
                // A4 without camera: no viewpoint possible (BCF needs camera or snapshot); the node id travels in reference_links.
                return [hasComponent ? new Components { Selection = [component] } : null];
            }

            var viewpoint = new Viewpoint_POST
            {
                Perspective_camera = perspective,
                Orthogonal_camera = perspective is null ? report.OrthogonalCamera : null,
                Snapshot = snapshot,
                Components = hasComponent && hasCamera ? new Components { Selection = [component] } : null,
            };
            await viewpoints.AddAsync(project, topic, viewpoint, cancellationToken);
            return [hasComponent ? new Components { Selection = [component] } : null];
        });

        await AttachModelFilesAsync(project.Id, Guid.Parse(created.Guid), cancellationToken);
        return Created((string?)null, created);
    }

    /// <summary>Status change from the MFE, e.g. withdrawal with reason (BR-09) or done after the proof upload.</summary>
    [HttpPost("projects/{projectId}/topics/{topicId}/status")]
    public async Task<ActionResult<Topic_GET>> ChangeStatus(string projectId, string topicId, StatusChange change, CancellationToken cancellationToken) =>
        await topics.SetStatusAsync(projectId, topicId, change.TopicStatus, change.Comment, cancellationToken);

    /// <summary>BCF-XML 3.0/2.1 import (A3, PBI 9993): multipart field <c>file</c> or the raw .bcfzip body.</summary>
    [HttpPost("projects/{projectId}/bcfxml")]
    [RequestSizeLimit(209715200)]
    public async Task<ActionResult<ImportReport>> ImportBcfXml(string projectId, CancellationToken cancellationToken)
    {
        var xml = HttpContext.RequestServices.GetRequiredService<BcfXmlService>();
        Stream content;
        if (Request.HasFormContentType && Request.Form.Files.FirstOrDefault() is { } file)
            content = file.OpenReadStream();
        else
        {
            var buffer = new MemoryStream();
            await Request.Body.CopyToAsync(buffer, cancellationToken);
            buffer.Position = 0;
            content = buffer;
        }

        await using (content)
            return await xml.ImportAsync(projectId, content, cancellationToken);
    }

    /// <summary>BCF-XML export of a project (<c>?version=3.0</c> or <c>2.1</c>).</summary>
    [HttpGet("projects/{projectId}/bcfxml")]
    public async Task<IActionResult> ExportBcfXml(string projectId, [FromQuery] string version = "3.0", CancellationToken cancellationToken = default)
    {
        var xml = HttpContext.RequestServices.GetRequiredService<BcfXmlService>();
        var (content, fileName) = await xml.ExportAsync(projectId, version, cancellationToken);
        return File(content, "application/octet-stream", fileName);
    }

    /// <summary>A presigned download URL for a document (proof) in gaeco-s3.</summary>
    [HttpGet("projects/{projectId}/documents/{documentId}/url")]
    public async Task<IActionResult> DocumentUrl(string projectId, string documentId, CancellationToken cancellationToken)
    {
        var url = await documents.PresignAsync(projectId, documentId, cancellationToken);
        return Ok(new { url = url.Url, expires_at = url.ExpiresAt });
    }

    /// <summary>Files header from the file references of the building (UC-11), when the report did not bring one.</summary>
    private async Task AttachModelFilesAsync(Guid projectId, Guid topicGuid, CancellationToken cancellationToken)
    {
        var info = HttpContext.RequestServices.GetRequiredService<FilesInformationService>();
        var files = await info.GetAsync(BcfContext.SupportedVersion, projectId.ToString(), cancellationToken);
        if (files.Count == 0 || !context.MayTopic(BcfActions.UpdateFiles))
            return;
        await topics.PutFilesAsync(BcfContext.SupportedVersion, projectId.ToString(), topicGuid.ToString(),
            files.Select(f => new File_PUT { Ifc_project = f.File.Ifc_project, Filename = f.File.Filename, Date = f.File.Date, Reference = f.File.Reference }),
            cancellationToken);
    }

    /// <summary>The use case named by the caller if assigned, else every assigned one; 404 for one not assigned.</summary>
    private List<Guid> Candidates(Guid? useCase)
    {
        useCases.RequireListed();
        if (useCase is not { } one)
            return [.. useCases.All];
        RequireAssigned(one);
        return [one];
    }

    private void RequireAssigned(Guid useCase)
    {
        useCases.RequireListed();
        if (!useCases.Contains(useCase))
            throw BcfException.NotFound($"The use case {useCase:D} is not assigned to bcfMaint.");
    }

    private static Snapshot_POST? Snapshot(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
            return null;
        var data = base64.Contains(',') ? base64[(base64.IndexOf(',') + 1)..] : base64;
        try
        {
            return new Snapshot_POST { Snapshot_type = Snapshot_POSTSnapshot_type.Png, Snapshot_data = Convert.FromBase64String(data) };
        }
        catch (FormatException)
        {
            throw BcfException.BadRequest("snapshot_png_base64 is no base64.");
        }
    }
}
