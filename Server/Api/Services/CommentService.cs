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
using Gaeco.BcfMaint.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace Gaeco.BcfMaint.Api.Services;

/// <summary>Comment services (3.4) with per-entity authorization and viewpoint reference (PBI 9988).</summary>
public sealed class CommentService(BcfContext context)
{
    public const int TextLimit = 1024;

    private static readonly IReadOnlySet<string> Filterable = new HashSet<string> { "author", "date" };
    private static readonly IReadOnlySet<string> Sortable = new HashSet<string> { "date" };

    public async Task<IReadOnlyList<Comment_GET>> ListAsync(string version, string projectId, string topicId, string? filter, string? orderby,
        bool includeAuthorization, CancellationToken cancellationToken)
    {
        var (_, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        var comments = await context.Db.Comments.AsNoTracking()
            .Where(c => c.TopicGuid == topic.Guid && c.DeletedAt == null)
            .OrderBy(c => c.Date)
            .ToListAsync(cancellationToken);
        var page = OData.Apply(comments, c => new Dictionary<string, object?> { ["author"] = c.Author, ["date"] = c.Date },
            Filterable, Sortable, filter, orderby, null, null, context.Options.MaxPageSize);
        return [.. page.Select(c => ToDto(c, includeAuthorization))];
    }

    public async Task<Comment_GET> GetAsync(string version, string projectId, string topicId, string commentId, bool includeAuthorization,
        CancellationToken cancellationToken)
    {
        var (_, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        return ToDto(await CommentAsync(topic, commentId, cancellationToken), includeAuthorization);
    }

    /// <param name="imported">BCF-XML import: keeps guid, date and author of the file.</param>
    public async Task<Comment_GET> CreateAsync(string version, string projectId, string topicId, Comment_POST body, CancellationToken cancellationToken,
        (Guid Guid, DateTimeOffset Date, string Author)? imported = null)
    {
        var (_, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        context.RequireTopic(BcfActions.CreateComment);
        if (body is null)
            throw BcfException.BadRequest("Request body is missing.");

        var guid = imported?.Guid ?? Guid.NewGuid();
        if (await context.Db.Comments.AnyAsync(c => c.Guid == guid, cancellationToken))
            throw BcfException.Conflict($"A comment with guid '{guid}' already exists.");

        var comment = new BcfComment
        {
            Guid = guid,
            TopicGuid = topic.Guid,
            Date = imported?.Date ?? context.Now,
            Author = imported?.Author ?? context.User.Id,
            Text = Text(body.Comment),
            ViewpointGuid = await ViewpointAsync(topic, body.Viewpoint_guid, cancellationToken),
            ReplyToCommentGuid = await ReplyToAsync(topic, body.Reply_to_comment_guid, cancellationToken),
        };
        context.Db.Comments.Add(comment);

        var actions = new List<BcfEventAction> { new() { Type = "comment_created" }, new() { Type = "comment_text_updated", Value = comment.Text } };
        if (comment.ViewpointGuid is { } viewpoint)
            actions.Add(new BcfEventAction { Type = "viewpoint_updated", Value = viewpoint.ToString("D") });
        context.RecordCommentEvent(topic, comment, actions);

        await context.Db.SaveChangesAsync(cancellationToken);
        return ToDto(comment, includeAuthorization: false);
    }

    public async Task<Comment_GET> UpdateAsync(string version, string projectId, string topicId, string commentId, Comment_PUT body,
        CancellationToken cancellationToken)
    {
        var (_, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        var comment = await CommentAsync(topic, commentId, cancellationToken);
        if (!context.CommentActions(comment).Contains(BcfActions.Update))
            throw BcfException.Forbidden("You may not update this comment.");
        if (body is null)
            throw BcfException.BadRequest("Request body is missing.");

        var actions = new List<BcfEventAction>();
        var text = Text(body.Comment);
        if (text != comment.Text)
            actions.Add(new BcfEventAction { Type = "comment_text_updated", Value = text });
        var viewpoint = await ViewpointAsync(topic, body.Viewpoint_guid, cancellationToken);
        if (viewpoint != comment.ViewpointGuid)
            actions.Add(viewpoint is null
                ? new BcfEventAction { Type = "viewpoint_removed" }
                : new BcfEventAction { Type = "viewpoint_updated", Value = viewpoint.Value.ToString("D") });

        comment.Text = text;
        comment.ViewpointGuid = viewpoint;
        comment.ModifiedDate = context.Now;
        comment.ModifiedAuthor = context.User.Id;
        context.RecordCommentEvent(topic, comment, actions);
        await context.Db.SaveChangesAsync(cancellationToken);
        return ToDto(comment, includeAuthorization: false);
    }

    /// <summary>Marks the comment deleted; it disappears from the API but stays in the database.</summary>
    public async Task DeleteAsync(string version, string projectId, string topicId, string commentId, CancellationToken cancellationToken)
    {
        var (_, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        var comment = await CommentAsync(topic, commentId, cancellationToken);
        if (!context.CommentActions(comment).Contains(BcfActions.Delete))
            throw BcfException.Forbidden("You may not delete this comment.");
        comment.DeletedAt = context.Now;
        await context.Db.SaveChangesAsync(cancellationToken);
    }

    private async Task<BcfComment> CommentAsync(BcfTopic topic, string commentId, CancellationToken cancellationToken)
    {
        var id = BcfContext.ParseGuid(commentId, "Comment");
        return await context.Db.Comments.FirstOrDefaultAsync(c => c.Guid == id && c.TopicGuid == topic.Guid && c.DeletedAt == null, cancellationToken)
               ?? throw BcfException.NotFound($"Comment '{commentId}' not found.");
    }

    private async Task<Guid?> ViewpointAsync(BcfTopic topic, string? viewpointGuid, CancellationToken cancellationToken)
    {
        var id = BcfContext.ParseOptionalGuid(viewpointGuid, "viewpoint_guid");
        if (id is { } v && !await context.Db.Viewpoints.AnyAsync(x => x.Guid == v && x.TopicGuid == topic.Guid && x.DeletedAt == null, cancellationToken))
            throw BcfException.BadRequest($"Viewpoint '{v}' does not belong to this topic.");
        return id;
    }

    private async Task<Guid?> ReplyToAsync(BcfTopic topic, string? replyTo, CancellationToken cancellationToken)
    {
        var id = BcfContext.ParseOptionalGuid(replyTo, "reply_to_comment_guid");
        if (id is { } r && !await context.Db.Comments.AnyAsync(x => x.Guid == r && x.TopicGuid == topic.Guid, cancellationToken))
            throw BcfException.BadRequest($"Comment '{r}' does not belong to this topic.");
        return id;
    }

    private static string Text(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw BcfException.BadRequest("comment is required.");
        if (text.Length > TextLimit)
            throw BcfException.BadRequest($"comment exceeds {TextLimit} characters.");
        return text;
    }

    private Comment_GET ToDto(BcfComment comment, bool includeAuthorization) => new()
    {
        Guid = comment.Guid.ToString("D"),
        Date = BcfContext.Format(comment.Date),
        Author = comment.Author,
        Comment = comment.Text,
        Topic_guid = comment.TopicGuid.ToString("D"),
        Viewpoint_guid = comment.ViewpointGuid?.ToString("D"),
        Reply_to_comment_guid = comment.ReplyToCommentGuid?.ToString("D"),
        Modified_date = BcfContext.Format(comment.ModifiedDate),
        Modified_author = comment.ModifiedAuthor,
        Authorization = includeAuthorization
            ? new Authorization2 { Comment_actions = ProjectService.Actions<Comment_actions, Anonymous3>(context.CommentActions(comment)) }
            : null,
    };
}

/// <summary>Topic and comment events services (3.9, PBI 9992).</summary>
public sealed class EventService(BcfContext context)
{
    private static readonly IReadOnlySet<string> TopicFilterable = new HashSet<string> { "topic_guid", "author", "type", "date" };
    private static readonly IReadOnlySet<string> CommentFilterable = new HashSet<string> { "comment_guid", "topic_guid", "author", "type", "date" };
    private static readonly IReadOnlySet<string> Sortable = new HashSet<string> { "date" };

    public async Task<IReadOnlyList<Topic_event_GET>> TopicEventsAsync(string version, string projectId, string? topicId, string? filter,
        string? orderby, string? top, string? skip, CancellationToken cancellationToken)
    {
        BcfContext.CheckVersion(version);
        var project = await context.ProjectAsync(projectId, cancellationToken);
        var query = context.Db.Events.AsNoTracking().Where(e => e.ProjectId == project.Id && e.CommentGuid == null);
        if (topicId is not null)
        {
            var topic = await context.TopicAsync(project, topicId, cancellationToken);
            query = query.Where(e => e.TopicGuid == topic.Guid);
        }

        var events = await query.OrderBy(e => e.Id).ToListAsync(cancellationToken);
        var page = OData.Apply(events, Fields, TopicFilterable, Sortable, filter, orderby, top, skip, context.Options.MaxPageSize);
        return [.. page.Select(e => new Topic_event_GET
        {
            Topic_guid = e.TopicGuid.ToString("D"),
            Date = BcfContext.Format(e.Date),
            Author = e.Author,
            Actions = [.. e.Actions.Select(a => new Event_action { Type = a.Type, Value = a.Value })],
        })];
    }

    public async Task<IReadOnlyList<Comment_event_GET>> CommentEventsAsync(string version, string projectId, string? topicId, string? commentId,
        string? filter, string? orderby, string? top, string? skip, CancellationToken cancellationToken)
    {
        BcfContext.CheckVersion(version);
        var project = await context.ProjectAsync(projectId, cancellationToken);
        var query = context.Db.Events.AsNoTracking().Where(e => e.ProjectId == project.Id && e.CommentGuid != null);
        if (topicId is not null)
        {
            var topic = await context.TopicAsync(project, topicId, cancellationToken);
            query = query.Where(e => e.TopicGuid == topic.Guid);
        }

        if (commentId is not null)
        {
            var comment = BcfContext.ParseGuid(commentId, "Comment");
            query = query.Where(e => e.CommentGuid == comment);
        }

        var events = await query.OrderBy(e => e.Id).ToListAsync(cancellationToken);
        var page = OData.Apply(events, Fields, CommentFilterable, Sortable, filter, orderby, top, skip, context.Options.MaxPageSize);
        return [.. page.Select(e => new Comment_event_GET
        {
            Comment_guid = e.CommentGuid!.Value.ToString("D"),
            Topic_guid = e.TopicGuid.ToString("D"),
            Date = BcfContext.Format(e.Date),
            Author = e.Author,
            Actions = [.. e.Actions.Select(a => new Event_action { Type = a.Type, Value = a.Value })],
        })];
    }

    private static IReadOnlyDictionary<string, object?> Fields(BcfEvent e) => new Dictionary<string, object?>
    {
        ["topic_guid"] = e.TopicGuid.ToString("D"),
        ["comment_guid"] = e.CommentGuid?.ToString("D"),
        ["author"] = e.Author,
        ["type"] = e.Actions.Select(a => a.Type).ToList(),
        ["date"] = e.Date,
    };
}
