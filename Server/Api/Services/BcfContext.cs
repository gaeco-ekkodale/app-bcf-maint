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
using Gaeco.BcfMaint.Api.Bcf;
using Gaeco.BcfMaint.Api.Options;
using Gaeco.BcfMaint.Domain.Bcf;
using Gaeco.BcfMaint.Domain.Models;
using Gaeco.BcfMaint.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Gaeco.BcfMaint.Api.Services;

/// <summary>Action names of the per-entity authorization (BCF API 3.0, 3.1.5).</summary>
public static class BcfActions
{
    public const string Update = "update";
    public const string CreateTopic = "createTopic";
    public const string CreateDocument = "createDocument";
    public const string UpdateBimSnippet = "updateBimSnippet";
    public const string UpdateRelatedTopics = "updateRelatedTopics";
    public const string UpdateDocumentReferences = "updateDocumentReferences";
    public const string UpdateFiles = "updateFiles";
    public const string CreateComment = "createComment";
    public const string CreateViewpoint = "createViewpoint";
    public const string Delete = "delete";
}

/// <summary>
/// What every BCF service needs: the database, the catalog and workflow, the caller, lookups that answer
/// 404 in the Foundation format, the authorization checks and the topic/comment event log.
/// </summary>
public sealed class BcfContext(
    BcfMaintDbContext db,
    TopicWorkflow workflow,
    ICurrentUser currentUser,
    AssignedUseCases useCases,
    TimeProvider clock,
    IOptions<BcfOptions> options)
{
    public const string SupportedVersion = "3.0";

    private BcfUser? _user;

    public BcfMaintDbContext Db => db;

    public TopicWorkflow Workflow => workflow;

    public BcfCatalog Catalog => workflow.Catalog;

    public BcfOptions Options => options.Value;

    public BcfUser User => _user ??= currentUser.Get();

    public CatalogRole Role => Catalog.Roles.TryGetValue(User.Role, out var role) ? role : new CatalogRole();

    public DateTimeOffset Now => clock.GetUtcNow();

    public static void CheckVersion(string version)
    {
        if (version != SupportedVersion)
            throw BcfException.UnsupportedVersion(version);
    }

    public static Guid ParseGuid(string? value, string what) =>
        Guid.TryParse(value, out var guid) ? guid : throw BcfException.NotFound($"{what} '{value}' not found.");

    /// <summary>The project; one of a use case not assigned to bcfMaint is not found.</summary>
    public async Task<BcfProject> ProjectAsync(string projectId, CancellationToken cancellationToken)
    {
        var id = ParseGuid(projectId, "Project");
        var project = await db.Projects.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (project is not null && !useCases.Contains(project.UseCaseId))
        {
            useCases.RequireListed();
            project = null;
        }

        return project ?? throw BcfException.NotFound($"Project '{projectId}' not found.");
    }

    public async Task<BcfTopic> TopicAsync(BcfProject project, string topicId, CancellationToken cancellationToken)
    {
        var id = ParseGuid(topicId, "Topic");
        return await db.Topics.FirstOrDefaultAsync(t => t.Guid == id && t.ProjectId == project.Id && t.DeletedAt == null, cancellationToken)
               ?? throw BcfException.NotFound($"Topic '{topicId}' not found.");
    }

    public async Task<(BcfProject Project, BcfTopic Topic)> ProjectAndTopicAsync(string version, string projectId, string topicId,
        CancellationToken cancellationToken)
    {
        CheckVersion(version);
        var project = await ProjectAsync(projectId, cancellationToken);
        return (project, await TopicAsync(project, topicId, cancellationToken));
    }

    public bool MayProject(string action) => Role.ProjectActions.Contains(action);

    public bool MayTopic(string action) => Role.TopicActions.Contains(action);

    public void RequireProject(string action)
    {
        if (!MayProject(action))
            throw BcfException.Forbidden($"The role '{User.Role}' may not {action} in this project.");
    }

    public void RequireTopic(string action)
    {
        if (!MayTopic(action))
            throw BcfException.Forbidden($"The role '{User.Role}' may not {action} on topics.");
    }

    /// <summary>Comment update/delete: operators on every comment, everyone else only on their own.</summary>
    public IReadOnlyList<string> CommentActions(BcfComment comment)
    {
        var own = string.Equals(comment.Author, User.Id, StringComparison.OrdinalIgnoreCase);
        return [.. Role.CommentActions.Where(_ => own || User.Role == "operator")];
    }

    public TopicState StateOf(BcfTopic topic, bool hasProof) =>
        new(Catalog.Extensions.TopicStatus.Find(topic.TopicStatus)?.Code, topic.AcceptedAt is not null, hasProof);

    /// <summary>
    /// The proofs of done reports (BR-08, A7): documents of a topic that the same topic references by
    /// document_guid. A document of another topic is no proof, even when this topic references it.
    /// </summary>
    public IQueryable<BcfDocument> ProofDocuments() =>
        db.Documents.Where(d => db.DocumentReferences.Any(r => r.TopicGuid == d.TopicGuid && r.DocumentGuid == d.Guid));

    public Task<bool> HasProofAsync(Guid topicGuid, CancellationToken cancellationToken) =>
        ProofDocuments().AnyAsync(d => d.TopicGuid == topicGuid, cancellationToken);

    public void RecordTopicEvent(BcfTopic topic, IReadOnlyCollection<BcfEventAction> actions)
    {
        if (actions.Count == 0)
            return;
        db.Events.Add(new BcfEvent
        {
            ProjectId = topic.ProjectId,
            TopicGuid = topic.Guid,
            Date = Now,
            Author = User.Id,
            Actions = [.. actions],
        });
    }

    public void RecordCommentEvent(BcfTopic topic, BcfComment comment, IReadOnlyCollection<BcfEventAction> actions)
    {
        if (actions.Count == 0)
            return;
        db.Events.Add(new BcfEvent
        {
            ProjectId = topic.ProjectId,
            TopicGuid = topic.Guid,
            CommentGuid = comment.Guid,
            Date = Now,
            Author = User.Id,
            Actions = [.. actions],
        });
    }

    /// <summary>BCF date-time: ISO 8601 UTC with milliseconds.</summary>
    public static string Format(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    public static string? Format(DateTimeOffset? value) => value is { } v ? Format(v) : null;

    public static DateTimeOffset? ParseDate(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed.ToUniversalTime()
            : throw BcfException.BadRequest($"{field}: '{value}' is no ISO 8601 date.");
    }

    public static Guid? ParseOptionalGuid(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        return Guid.TryParse(value, out var guid) ? guid : throw BcfException.BadRequest($"{field}: '{value}' is no GUID.");
    }
}
