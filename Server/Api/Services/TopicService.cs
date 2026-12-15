// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.BcfMaint.Api.Bcf;
using Gaeco.BcfMaint.Api.Bcf.Generated;
using Gaeco.BcfMaint.Api.Storage;
using Gaeco.BcfMaint.Domain.Bcf;
using Gaeco.BcfMaint.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace Gaeco.BcfMaint.Api.Services;

/// <summary>
/// Topic services (3.2), BIM snippet (3.2.6/3.2.7), files header (3.3), related topics (3.6) and
/// document references (3.7). Every write is validated against the extensions (BR-06, E2) and the
/// status rules (BR-08, E5, A7), logged as topic events and mirrored to the graph via the outbox.
/// </summary>
public sealed class TopicService(BcfContext context, GraphLinkService graphLink, IObjectStorage storage)
{
    public const int TitleLimit = 128;

    private static readonly IReadOnlySet<string> Filterable = new HashSet<string>
    {
        "creation_author", "modified_author", "assigned_to", "stage", "topic_status", "topic_type",
        "creation_date", "modified_date", "labels", "priority", "title", "due_date", "server_assigned_id", "index",
    };

    private static readonly IReadOnlySet<string> Sortable = new HashSet<string>
    {
        "creation_date", "modified_date", "server_assigned_id", "index", "title", "priority", "due_date",
    };

    public async Task<IReadOnlyList<Topic_GET>> ListAsync(string version, string projectId, string? filter, string? orderby,
        string? top, string? skip, bool includeAuthorization, CancellationToken cancellationToken)
    {
        BcfContext.CheckVersion(version);
        var project = await context.ProjectAsync(projectId, cancellationToken);
        var topics = await context.Db.Topics.AsNoTracking()
            .Where(t => t.ProjectId == project.Id && t.DeletedAt == null)
            .OrderBy(t => t.Number)
            .ToListAsync(cancellationToken);

        var page = OData.Apply(topics, Fields, Filterable, Sortable, filter, orderby, top, skip, context.Options.MaxPageSize);
        var proofs = includeAuthorization ? await ProofTopicsAsync(page.Select(t => t.Guid), cancellationToken) : [];
        return [.. page.Select(t => ToDto(t, includeAuthorization, proofs.Contains(t.Guid)))];
    }

    public async Task<Topic_GET> GetAsync(string version, string projectId, string topicId, bool includeAuthorization,
        CancellationToken cancellationToken)
    {
        var (_, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        return ToDto(topic, includeAuthorization, includeAuthorization && await context.HasProofAsync(topic.Guid, cancellationToken));
    }

    /// <summary>
    /// Creates a topic. <paramref name="viewpoints"/> are created with it by the MFE (report from the
    /// node viewer, 5.1 step 2) and the BCF-XML import, so the link node finds its element at once.
    /// </summary>
    public async Task<Topic_GET> CreateAsync(string version, string projectId, Topic_POST body, CancellationToken cancellationToken,
        Func<BcfTopic, Task<IReadOnlyList<Components?>>>? viewpoints = null)
    {
        BcfContext.CheckVersion(version);
        var project = await context.ProjectAsync(projectId, cancellationToken);
        context.RequireProject(BcfActions.CreateTopic);
        if (body is null)
            throw BcfException.BadRequest("Request body is missing.");

        var guid = BcfContext.ParseOptionalGuid(body.Guid, "guid") ?? Guid.NewGuid();
        if (await context.Db.Topics.AnyAsync(t => t.Guid == guid, cancellationToken))
            throw BcfException.Conflict($"A topic with guid '{guid}' already exists.");

        var extensions = context.Catalog.Extensions;
        var type = Require(extensions.TopicType, "topic_type", body.Topic_type);
        var statusItem = body.Topic_status is null ? context.Catalog.InitialStatus : Require(extensions.TopicStatus, "topic_status", body.Topic_status);
        if (!statusItem.Initial)
            throw BcfException.BadRequest($"A new topic starts in '{context.Catalog.InitialStatus.Label}'.");

        var topic = new BcfTopic
        {
            Guid = guid,
            ProjectId = project.Id,
            TopicType = type.Label,
            TopicStatus = statusItem.Label,
            CreationDate = context.Now,
            CreationAuthor = context.User.Id,
        };
        Apply(topic, body.Title, body.Priority, body.Labels, body.Stage, body.Assigned_to, body.Description, body.Due_date,
            body.Reference_links, body.Index, body.Bim_snippet, isNew: true);

        project.LastNumber++;
        topic.Number = project.LastNumber;
        topic.ServerAssignedId = $"{project.IdPrefix}-{topic.Number:00000}";
        context.Db.Topics.Add(topic);
        context.RecordTopicEvent(topic, InitialActions(topic));

        var components = viewpoints is null ? [] : await viewpoints(topic);
        await graphLink.OnCreatedAsync(project, topic, components, cancellationToken);
        await SaveAsync(cancellationToken);
        return ToDto(topic, includeAuthorization: false, hasProof: false);
    }

    public async Task<Topic_GET> UpdateAsync(string version, string projectId, string topicId, Topic_PUT body, CancellationToken cancellationToken)
    {
        var (project, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        if (body is null)
            throw BcfException.BadRequest("Request body is missing.");

        var extensions = context.Catalog.Extensions;
        var type = Require(extensions.TopicType, "topic_type", body.Topic_type);
        var target = Require(extensions.TopicStatus, "topic_status", body.Topic_status);
        var current = extensions.TopicStatus.Find(topic.TopicStatus);

        var actions = new List<BcfEventAction>();
        var contentChanges = Diff(topic, body, type.Label, actions);
        if (contentChanges && !context.MayTopic(BcfActions.Update))
            throw BcfException.Forbidden($"The role '{context.User.Role}' may not update topics.");

        // PUT replaces the snippet too; it needs its own permission (3.2.7).
        if (SnippetChanged(topic, body.Bim_snippet))
            context.RequireTopic(BcfActions.UpdateBimSnippet);

        if (current?.Code != target.Code)
        {
            var decision = context.Workflow.Decide(context.User.Role, context.StateOf(topic, await context.HasProofAsync(topic.Guid, cancellationToken)), target.Code);
            Throw(decision);
            await ChangeStatusAsync(project, topic, current?.Code, target, actions, cancellationToken);
        }

        Apply(topic, body.Title, body.Priority, body.Labels, body.Stage, body.Assigned_to, body.Description, body.Due_date,
            body.Reference_links, body.Index, body.Bim_snippet, isNew: false);
        topic.TopicType = type.Label;
        Touch(topic);
        context.RecordTopicEvent(topic, actions);
        await SaveAsync(cancellationToken);
        return ToDto(topic, includeAuthorization: false, hasProof: false);
    }

    /// <summary>
    /// Changes only the status (MFE, withdrawal from gaeco with a comment, BR-09). The comment is
    /// stored on the topic in the same transaction.
    /// </summary>
    public async Task<Topic_GET> SetStatusAsync(string projectId, string topicId, string status, string? comment, CancellationToken cancellationToken)
    {
        var (project, topic) = await context.ProjectAndTopicAsync(BcfContext.SupportedVersion, projectId, topicId, cancellationToken);
        var target = Require(context.Catalog.Extensions.TopicStatus, "topic_status", status);
        var current = context.Catalog.Extensions.TopicStatus.Find(topic.TopicStatus);
        Throw(context.Workflow.Decide(context.User.Role, context.StateOf(topic, await context.HasProofAsync(topic.Guid, cancellationToken)), target.Code));

        var actions = new List<BcfEventAction>();
        await ChangeStatusAsync(project, topic, current?.Code, target, actions, cancellationToken);
        Touch(topic);
        context.RecordTopicEvent(topic, actions);

        if (!string.IsNullOrWhiteSpace(comment))
        {
            var entity = new BcfComment { Guid = Guid.NewGuid(), TopicGuid = topic.Guid, Date = context.Now, Author = context.User.Id, Text = comment.Trim() };
            context.Db.Comments.Add(entity);
            context.RecordCommentEvent(topic, entity, [new BcfEventAction { Type = "comment_created" }]);
        }

        await SaveAsync(cancellationToken);
        return ToDto(topic, includeAuthorization: true, hasProof: await context.HasProofAsync(topic.Guid, cancellationToken));
    }

    /// <summary>
    /// BCF-XML import (A3): brings a new topic to the status of the file along the status set, so the graph
    /// gets the same changes as via the API (order on acceptance). Done is not importable without a proof
    /// document and fails like via the API (BR-08, A7). The rules apply, the importer's role does not.
    /// </summary>
    public async Task ApplyImportedStatusAsync(BcfProject project, BcfTopic topic, string? status, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(status))
            return;
        var target = Require(context.Catalog.Extensions.TopicStatus, "topic_status", status);
        string[] path = target.Code switch
        {
            StatusCode.InProgress => [StatusCode.Accepted, StatusCode.InProgress],
            StatusCode.Done => [StatusCode.Accepted, StatusCode.Done],
            StatusCode.Open => [],
            _ => [target.Code],
        };

        foreach (var code in path)
        {
            var step = context.Catalog.Extensions.TopicStatus.ByCode(code)!;
            var current = context.Catalog.Extensions.TopicStatus.Find(topic.TopicStatus)?.Code;
            Throw(context.Workflow.Decide(context.User.Role, context.StateOf(topic, await context.HasProofAsync(topic.Guid, cancellationToken)), code, checkRole: false));
            var actions = new List<BcfEventAction>();
            await ChangeStatusAsync(project, topic, current, step, actions, cancellationToken);
            context.RecordTopicEvent(topic, actions);
        }

        await SaveAsync(cancellationToken);
    }

    /// <summary>DELETE marks the topic as deleted and cancels its order; nothing is removed (BR-09).</summary>
    public async Task DeleteAsync(string version, string projectId, string topicId, CancellationToken cancellationToken)
    {
        var (project, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        context.RequireTopic(BcfActions.Delete);
        var current = context.Catalog.Extensions.TopicStatus.Find(topic.TopicStatus)?.Code;
        if (current is StatusCode.Accepted or StatusCode.InProgress)
            await graphLink.OnStatusChangedAsync(project, topic, current, StatusCode.Withdrawn, cancellationToken);
        topic.DeletedAt = context.Now;
        Touch(topic);
        await SaveAsync(cancellationToken);
    }

    // ----- BIM snippet (3.2.6, 3.2.7) -----

    public async Task<Stream> GetSnippetAsync(string version, string projectId, string topicId, CancellationToken cancellationToken)
    {
        var (_, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        if (topic.SnippetReference is null || topic.SnippetIsExternal)
            throw BcfException.NotFound("The topic has no BIM snippet stored on this server.");
        var (content, _) = await storage.GetAsync(topic.SnippetReference, cancellationToken)
                           ?? throw BcfException.NotFound("The BIM snippet file is missing.");
        return content;
    }

    public async Task PutSnippetAsync(string version, string projectId, string topicId, Stream content, string? contentType,
        CancellationToken cancellationToken)
    {
        var (project, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        context.RequireTopic(BcfActions.UpdateBimSnippet);
        if (topic.SnippetType is null)
            throw BcfException.BadRequest("Set bim_snippet (snippet_type, is_external=false) on the topic before uploading its file.");

        var key = ObjectKeys.Snippet(project.Id, topic.Guid);
        await storage.PutAsync(key, content, contentType ?? "application/octet-stream", cancellationToken);
        topic.SnippetReference = key;
        topic.SnippetIsExternal = false;
        topic.SnippetContentType = contentType;
        Touch(topic);
        await SaveAsync(cancellationToken);
    }

    // ----- Files header (3.3) -----

    public async Task<IReadOnlyList<File_GET>> GetFilesAsync(string version, string projectId, string topicId, CancellationToken cancellationToken)
    {
        var (_, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        return [.. topic.Files.Select(ToDto)];
    }

    public async Task<IReadOnlyList<File_GET>> PutFilesAsync(string version, string projectId, string topicId, IEnumerable<File_PUT>? files,
        CancellationToken cancellationToken)
    {
        var (_, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        context.RequireTopic(BcfActions.UpdateFiles);
        topic.Files = [.. (files ?? []).Select(f => new TopicFile
        {
            IfcProject = f.Ifc_project,
            IfcSpatialStructureElement = f.Ifc_spatial_structure_element,
            Filename = f.Filename,
            Date = BcfContext.ParseDate(f.Date, "date"),
            Reference = f.Reference,
        })];
        Touch(topic);
        await SaveAsync(cancellationToken);
        return [.. topic.Files.Select(ToDto)];
    }

    // ----- Related topics (3.6) -----

    public async Task<IReadOnlyList<Related_topic_GET>> GetRelatedAsync(string version, string projectId, string topicId, CancellationToken cancellationToken)
    {
        var (_, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        return [.. topic.RelatedTopics.Select(r => new Related_topic_GET { Related_topic_guid = r.ToString("D") })];
    }

    public async Task<IReadOnlyList<Related_topic_GET>> PutRelatedAsync(string version, string projectId, string topicId,
        IEnumerable<Related_topic_PUT>? related, CancellationToken cancellationToken)
    {
        var (_, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        context.RequireTopic(BcfActions.UpdateRelatedTopics);
        var guids = (related ?? []).Select(r => BcfContext.ParseOptionalGuid(r.Related_topic_guid, "related_topic_guid")
                                                ?? throw BcfException.BadRequest("related_topic_guid is required.")).Distinct().ToList();
        if (guids.Contains(topic.Guid))
            throw BcfException.BadRequest("A topic cannot be related to itself.");
        var known = await context.Db.Topics.Where(t => guids.Contains(t.Guid) && t.ProjectId == topic.ProjectId).Select(t => t.Guid).ToListAsync(cancellationToken);
        var unknown = guids.Except(known).ToList();
        if (unknown.Count > 0)
            throw BcfException.BadRequest($"Unknown related topic(s): {string.Join(", ", unknown)}.");
        topic.RelatedTopics = guids;
        Touch(topic);
        await SaveAsync(cancellationToken);
        return [.. guids.Select(r => new Related_topic_GET { Related_topic_guid = r.ToString("D") })];
    }

    // ----- Document references (3.7) -----

    public async Task<IReadOnlyList<Document_reference_GET>> GetDocumentReferencesAsync(string version, string projectId, string topicId,
        CancellationToken cancellationToken)
    {
        var (_, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        var references = await context.Db.DocumentReferences.AsNoTracking().Where(r => r.TopicGuid == topic.Guid).ToListAsync(cancellationToken);
        return [.. references.Select(ToDto)];
    }

    public async Task<Document_reference_GET> AddDocumentReferenceAsync(string version, string projectId, string topicId,
        Document_reference_POST body, CancellationToken cancellationToken)
    {
        var (project, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        context.RequireTopic(BcfActions.UpdateDocumentReferences);
        if (body is null)
            throw BcfException.BadRequest("Request body is missing.");
        var guid = BcfContext.ParseOptionalGuid(body.Guid, "guid") ?? Guid.NewGuid();
        if (await context.Db.DocumentReferences.AnyAsync(r => r.Guid == guid, cancellationToken))
            throw BcfException.Conflict($"A document reference with guid '{guid}' already exists.");

        var reference = new BcfDocumentReference { Guid = guid, TopicGuid = topic.Guid };
        await ApplyReferenceAsync(project, reference, body.Document_guid, body.Url, body.Description, cancellationToken);
        context.Db.DocumentReferences.Add(reference);
        Touch(topic);
        await SaveAsync(cancellationToken);
        return ToDto(reference);
    }

    public async Task<Document_reference_GET> UpdateDocumentReferenceAsync(string version, string projectId, string topicId,
        string referenceId, Document_reference_PUT body, CancellationToken cancellationToken)
    {
        var (project, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        context.RequireTopic(BcfActions.UpdateDocumentReferences);
        var id = BcfContext.ParseGuid(referenceId, "Document reference");
        var reference = await context.Db.DocumentReferences.FirstOrDefaultAsync(r => r.Guid == id && r.TopicGuid == topic.Guid, cancellationToken)
                        ?? throw BcfException.NotFound($"Document reference '{referenceId}' not found.");
        if (body is null)
            throw BcfException.BadRequest("Request body is missing.");
        await ApplyReferenceAsync(project, reference, body.Document_guid, body.Url, body.Description, cancellationToken);
        Touch(topic);
        await SaveAsync(cancellationToken);
        return ToDto(reference);
    }

    /// <summary>Either url or document_guid, never both (3.7); the document must exist in the project.</summary>
    private async Task ApplyReferenceAsync(BcfProject project, BcfDocumentReference reference, string? documentGuid, string? url,
        string? description, CancellationToken cancellationToken)
    {
        var document = BcfContext.ParseOptionalGuid(documentGuid, "document_guid");
        var hasUrl = !string.IsNullOrWhiteSpace(url);
        if (document is null == !hasUrl)
            throw BcfException.BadRequest("A document reference has either url or document_guid, never both and never neither.");
        if (document is { } d && !await context.Db.Documents.AnyAsync(x => x.Guid == d && x.ProjectId == project.Id, cancellationToken))
            throw BcfException.BadRequest($"Document '{d}' does not exist in this project.");
        if (hasUrl && !Uri.TryCreate(url, UriKind.Absolute, out _))
            throw BcfException.BadRequest($"url '{url}' is no absolute URI.");

        reference.DocumentGuid = document;
        reference.Url = hasUrl ? url!.Trim() : null;
        reference.Description = description;
    }

    // ----- Status workflow -----

    private async Task ChangeStatusAsync(BcfProject project, BcfTopic topic, string? fromCode, CatalogItem target,
        List<BcfEventAction> actions, CancellationToken cancellationToken)
    {
        topic.TopicStatus = target.Label;
        actions.Add(new BcfEventAction { Type = "status_updated", Value = target.Label });
        switch (target.Code)
        {
            case StatusCode.Accepted:
                topic.AcceptedAt ??= context.Now;
                break;
            case StatusCode.Done:
                topic.DoneAt = context.Now;
                break;
            case StatusCode.Withdrawn:
                topic.WithdrawnAt = context.Now;
                break;
        }

        await graphLink.OnStatusChangedAsync(project, topic, fromCode, target.Code, cancellationToken);
    }

    private static void Throw(WorkflowDecision decision)
    {
        switch (decision.Outcome)
        {
            case WorkflowOutcome.Invalid:
                throw BcfException.BadRequest(decision.Message!);
            case WorkflowOutcome.Forbidden:
                throw BcfException.Forbidden(decision.Message!);
        }
    }

    // ----- Field handling -----

    private void Apply(BcfTopic topic, string? title, string? priority, IEnumerable<string>? labels, string? stage, string? assignedTo,
        string? description, string? dueDate, IEnumerable<string>? referenceLinks, int? index, Bim_snippet? snippet, bool isNew)
    {
        var extensions = context.Catalog.Extensions;
        if (string.IsNullOrWhiteSpace(title))
            throw BcfException.BadRequest("title is required.");
        if (title.Length > TitleLimit)
            throw BcfException.BadRequest($"title exceeds {TitleLimit} characters.");

        topic.Title = title.Trim();
        topic.Priority = Optional(extensions.Priority, "priority", priority);
        topic.Labels = [.. (labels ?? []).Distinct().Select(l => Require(extensions.TopicLabel, "topic_label", l).Label)];
        topic.Stage = Optional(extensions.Stage, "stage", stage);
        topic.AssignedTo = string.IsNullOrWhiteSpace(assignedTo) ? null : assignedTo.Trim();
        topic.Description = string.IsNullOrWhiteSpace(description) ? null : description;
        topic.DueDate = BcfContext.ParseDate(dueDate, "due_date");
        topic.ReferenceLinks = [.. (referenceLinks ?? []).Where(l => !string.IsNullOrWhiteSpace(l))];
        topic.Index = index;

        if (snippet is null)
        {
            if (!isNew)
                ClearSnippet(topic);
            return;
        }

        if (string.IsNullOrWhiteSpace(snippet.Snippet_type) || !ProjectService.SnippetTypes.Contains(snippet.Snippet_type))
            throw BcfException.BadRequest($"bim_snippet.snippet_type must be one of {string.Join(", ", ProjectService.SnippetTypes)}.");
        var external = snippet.Is_external;
        if (string.IsNullOrWhiteSpace(snippet.Reference_schema))
            throw BcfException.BadRequest("bim_snippet.reference_schema is required (URI of the schema of the snippet).");
        if (external && !Uri.TryCreate(snippet.Reference, UriKind.Absolute, out _))
            throw BcfException.BadRequest("An external bim_snippet needs an absolute reference URL.");
        topic.SnippetType = snippet.Snippet_type;
        topic.SnippetIsExternal = external;
        topic.SnippetReferenceSchema = snippet.Reference_schema;
        if (external)
            topic.SnippetReference = snippet.Reference;
    }

    private static void ClearSnippet(BcfTopic topic)
    {
        topic.SnippetType = null;
        topic.SnippetIsExternal = false;
        topic.SnippetReference = null;
        topic.SnippetReferenceSchema = null;
        topic.SnippetContentType = null;
    }

    private static bool SnippetChanged(BcfTopic topic, Bim_snippet? snippet) =>
        snippet is null
            ? topic.SnippetType is not null
            : snippet.Snippet_type != topic.SnippetType
              || snippet.Is_external != topic.SnippetIsExternal
              || snippet.Reference_schema != topic.SnippetReferenceSchema
              || (topic.SnippetIsExternal && snippet.Reference != topic.SnippetReference);

    /// <summary>Topic events for every changed field (BCF 3.0 topic event types). True if content (not status) changed.</summary>
    private bool Diff(BcfTopic topic, Topic_PUT body, string typeLabel, List<BcfEventAction> actions)
    {
        var extensions = context.Catalog.Extensions;
        var before = actions.Count;
        if (body.Title?.Trim() != topic.Title)
            actions.Add(new BcfEventAction { Type = "title_updated", Value = body.Title?.Trim() });
        if (typeLabel != topic.TopicType)
            actions.Add(new BcfEventAction { Type = "type_updated", Value = typeLabel });
        Change("description", topic.Description, string.IsNullOrWhiteSpace(body.Description) ? null : body.Description, actions);
        Change("priority", topic.Priority, extensions.Priority.Find(body.Priority)?.Label ?? body.Priority, actions);
        Change("due_date", BcfContext.Format(topic.DueDate), BcfContext.Format(BcfContext.ParseDate(body.Due_date, "due_date")), actions);
        Change("assigned_to", topic.AssignedTo, string.IsNullOrWhiteSpace(body.Assigned_to) ? null : body.Assigned_to.Trim(), actions);

        var stage = extensions.Stage.Find(body.Stage)?.Label ?? body.Stage;
        if (topic.Stage is null && stage is not null)
            actions.Add(new BcfEventAction { Type = "stage_added", Value = stage });
        else if (topic.Stage is not null && stage is null)
            actions.Add(new BcfEventAction { Type = "stage_removed", Value = topic.Stage });
        else if (topic.Stage != stage)
            actions.Add(new BcfEventAction { Type = "stage_updated", Value = stage });

        var labels = (body.Labels ?? []).Select(l => extensions.TopicLabel.Find(l)?.Label ?? l).ToList();
        actions.AddRange(labels.Except(topic.Labels).Select(l => new BcfEventAction { Type = "label_added", Value = l }));
        actions.AddRange(topic.Labels.Except(labels).Select(l => new BcfEventAction { Type = "label_removed", Value = l }));

        var contentChanged = actions.Count > before
                             || !topic.ReferenceLinks.SequenceEqual(body.Reference_links ?? [])
                             || topic.Index != body.Index;
        return contentChanged;
    }

    private static void Change(string field, string? before, string? after, List<BcfEventAction> actions)
    {
        if (before == after)
            return;
        actions.Add(after is null
            ? new BcfEventAction { Type = $"{field}_removed" }
            : new BcfEventAction { Type = $"{field}_updated", Value = after });
    }

    /// <summary>Creating a topic produces events for all initially set fields (PBI 9992).</summary>
    private static List<BcfEventAction> InitialActions(BcfTopic topic)
    {
        var actions = new List<BcfEventAction>
        {
            new() { Type = "topic_created" },
            new() { Type = "title_updated", Value = topic.Title },
            new() { Type = "type_updated", Value = topic.TopicType },
            new() { Type = "status_updated", Value = topic.TopicStatus },
        };
        if (topic.Description is not null)
            actions.Add(new BcfEventAction { Type = "description_updated", Value = topic.Description });
        if (topic.Priority is not null)
            actions.Add(new BcfEventAction { Type = "priority_updated", Value = topic.Priority });
        if (topic.DueDate is not null)
            actions.Add(new BcfEventAction { Type = "due_date_updated", Value = BcfContext.Format(topic.DueDate) });
        if (topic.AssignedTo is not null)
            actions.Add(new BcfEventAction { Type = "assigned_to_updated", Value = topic.AssignedTo });
        if (topic.Stage is not null)
            actions.Add(new BcfEventAction { Type = "stage_added", Value = topic.Stage });
        actions.AddRange(topic.Labels.Select(l => new BcfEventAction { Type = "label_added", Value = l }));
        return actions;
    }

    private void Touch(BcfTopic topic)
    {
        topic.ModifiedDate = context.Now;
        topic.ModifiedAuthor = context.User.Id;
    }

    private static CatalogItem Require(CatalogList list, string field, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw BcfException.BadRequest($"{field} is required (project extensions: {string.Join(", ", list.Labels)}).");
        return list.Find(value) ?? throw BcfException.BadRequest(TopicWorkflow.CheckValue(list, field, value)!);
    }

    private static string? Optional(CatalogList list, string field, string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Require(list, field, value).Label;

    /// <summary>Saves; a concurrent change of the topic or project becomes a <see cref="BcfException"/>, which the BCF-XML import reports per topic.</summary>
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await context.Db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw BcfException.ChangedConcurrently();
        }
    }

    private async Task<HashSet<Guid>> ProofTopicsAsync(IEnumerable<Guid> topics, CancellationToken cancellationToken)
    {
        var ids = topics.ToList();
        return [.. await context.ProofDocuments().Where(d => d.TopicGuid != null && ids.Contains(d.TopicGuid.Value))
            .Select(d => d.TopicGuid!.Value).Distinct().ToListAsync(cancellationToken)];
    }

    private static IReadOnlyDictionary<string, object?> Fields(BcfTopic t) => new Dictionary<string, object?>
    {
        ["creation_author"] = t.CreationAuthor,
        ["modified_author"] = t.ModifiedAuthor,
        ["assigned_to"] = t.AssignedTo,
        ["stage"] = t.Stage,
        ["topic_status"] = t.TopicStatus,
        ["topic_type"] = t.TopicType,
        ["creation_date"] = t.CreationDate,
        ["modified_date"] = t.ModifiedDate,
        ["labels"] = t.Labels,
        ["priority"] = t.Priority,
        ["title"] = t.Title,
        ["due_date"] = t.DueDate,
        ["server_assigned_id"] = t.ServerAssignedId,
        ["index"] = t.Index is { } i ? (double)i : null,
    };

    public Topic_GET ToDto(BcfTopic topic, bool includeAuthorization, bool hasProof) => new()
    {
        Guid = topic.Guid.ToString("D"),
        Server_assigned_id = topic.ServerAssignedId,
        Topic_type = topic.TopicType,
        Topic_status = topic.TopicStatus,
        Reference_links = [.. topic.ReferenceLinks],
        Title = topic.Title,
        Priority = topic.Priority,
        Index = topic.Index,
        Labels = [.. topic.Labels],
        Creation_date = BcfContext.Format(topic.CreationDate),
        Creation_author = topic.CreationAuthor,
        Modified_date = BcfContext.Format(topic.ModifiedDate),
        Modified_author = topic.ModifiedAuthor,
        Assigned_to = topic.AssignedTo,
        Stage = topic.Stage,
        Description = topic.Description,
        Due_date = BcfContext.Format(topic.DueDate),
        Bim_snippet = topic.SnippetType is null
            ? null
            : new Bim_snippet
            {
                Snippet_type = topic.SnippetType,
                Is_external = topic.SnippetIsExternal,
                Reference = topic.SnippetIsExternal ? topic.SnippetReference ?? string.Empty : "snippet",
                Reference_schema = topic.SnippetReferenceSchema ?? string.Empty,
            },
        Authorization = includeAuthorization ? Authorization(topic, hasProof) : null,
    };

    /// <summary>Per-entity authorization (1.2.1): the statuses this user may set now and the topic actions.</summary>
    private Authorization3 Authorization(BcfTopic topic, bool hasProof)
    {
        var statuses = context.Workflow.AllowedStatusCodes(context.User.Role, context.StateOf(topic, hasProof))
            .Select(code => context.Catalog.Extensions.TopicStatus.ByCode(code)!.Label);
        return new Authorization3
        {
            Topic_actions = ProjectService.Actions<Topic_actions, Anonymous2>(context.Role.TopicActions),
            Topic_status = [.. statuses],
        };
    }

    private static File_GET ToDto(TopicFile file) => new()
    {
        Ifc_project = file.IfcProject,
        Ifc_spatial_structure_element = file.IfcSpatialStructureElement,
        Filename = file.Filename,
        Date = BcfContext.Format(file.Date),
        Reference = file.Reference,
    };

    private static Document_reference_GET ToDto(BcfDocumentReference reference) => new()
    {
        Guid = reference.Guid.ToString("D"),
        Document_guid = reference.DocumentGuid?.ToString("D"),
        Url = reference.Url,
        Description = reference.Description,
    };
}
