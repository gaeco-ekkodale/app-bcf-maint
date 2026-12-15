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
using Gaeco.BcfMaint.Domain.Models;
using Gaeco.Graph.Projection;
using Gaeco.UseCase.Projection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Gaeco.BcfMaint.Infrastructure;

/// <summary>
/// Postgres of bcfMaint: the BCF entities (source of truth for content, status, comments, viewpoints
/// and documents, BR-01), the outbox of graph changes (BR-12), the graphs of the assigned use cases
/// (Gaeco.Graph.Projection), the use case names (Gaeco.UseCase.Projection) and the IFC models announced
/// by the IFC importer.
/// Binary content (snapshots, bitmaps, documents, BIM snippets) lies in gaeco-s3; only object keys here.
/// </summary>
public class BcfMaintDbContext(DbContextOptions<BcfMaintDbContext> options, IOutboxNotifier? outboxNotifier = null) : DbContext(options)
{
    public DbSet<BcfProject> Projects => Set<BcfProject>();

    public DbSet<BcfTopic> Topics => Set<BcfTopic>();

    public DbSet<BcfComment> Comments => Set<BcfComment>();

    public DbSet<BcfViewpoint> Viewpoints => Set<BcfViewpoint>();

    public DbSet<BcfBitmap> Bitmaps => Set<BcfBitmap>();

    public DbSet<BcfDocument> Documents => Set<BcfDocument>();

    public DbSet<BcfDocumentReference> DocumentReferences => Set<BcfDocumentReference>();

    public DbSet<BcfEvent> Events => Set<BcfEvent>();

    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    public DbSet<ConsumerCheckpoint> ConsumerCheckpoints => Set<ConsumerCheckpoint>();

    public DbSet<IfcFile> IfcFiles => Set<IfcFile>();

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        RaiseTopicVersions();
        var outboxWritten = HasNewOutboxMessages();
        var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        NotifyOutbox(outboxWritten);
        return result;
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        RaiseTopicVersions();
        var outboxWritten = HasNewOutboxMessages();
        var result = base.SaveChanges(acceptAllChangesOnSuccess);
        NotifyOutbox(outboxWritten);
        return result;
    }

    /// <summary>
    /// Every changed topic gets the next <see cref="BcfTopic.Version"/>; the update only applies to the version
    /// it was read with, otherwise the save fails with a <see cref="DbUpdateConcurrencyException"/> and nothing of it is kept.
    /// </summary>
    private void RaiseTopicVersions()
    {
        foreach (var entry in ChangeTracker.Entries<BcfTopic>().Where(e => e.State == EntityState.Modified))
            entry.Entity.Version = entry.Property(t => t.Version).OriginalValue + 1;
    }

    private bool HasNewOutboxMessages() =>
        outboxNotifier is not null && ChangeTracker.Entries<OutboxMessage>().Any(e => e.State == EntityState.Added);

    /// <summary>Wakes the dispatcher once the new changes are committed; inside an open transaction that is its owner's job.</summary>
    private void NotifyOutbox(bool outboxWritten)
    {
        if (outboxWritten && Database.CurrentTransaction is null)
            outboxNotifier!.OutboxWritten();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ConfigureBcf(modelBuilder);
        ConfigureProjection(modelBuilder);
    }

    private static void ConfigureBcf(ModelBuilder modelBuilder)
    {
        var project = modelBuilder.Entity<BcfProject>();
        project.ToTable("bcf_project");
        project.HasKey(p => p.Id);
        project.Property(p => p.Id).HasColumnName("id");
        project.Property(p => p.UseCaseId).HasColumnName("use_case_id");
        project.Property(p => p.BuildingNodeId).HasColumnName("building_node_id");
        project.Property(p => p.Name).HasColumnName("name").IsRequired();
        project.Property(p => p.IdPrefix).HasColumnName("id_prefix").IsRequired();
        project.Property(p => p.LastNumber).HasColumnName("last_number").IsConcurrencyToken();
        project.Property(p => p.CreatedAt).HasColumnName("created_at");
        project.Property(p => p.ModifiedAt).HasColumnName("modified_at");
        project.HasIndex(p => new { p.UseCaseId, p.BuildingNodeId }).IsUnique();

        var topic = modelBuilder.Entity<BcfTopic>();
        topic.ToTable("bcf_topic");
        topic.HasKey(t => t.Guid);
        topic.Property(t => t.Guid).HasColumnName("guid");
        topic.Property(t => t.ProjectId).HasColumnName("project_id");
        topic.Property(t => t.ServerAssignedId).HasColumnName("server_assigned_id").IsRequired();
        topic.Property(t => t.Number).HasColumnName("number");
        topic.Property(t => t.TopicType).HasColumnName("topic_type").IsRequired();
        topic.Property(t => t.TopicStatus).HasColumnName("topic_status").IsRequired();
        Json(topic.Property(t => t.ReferenceLinks)).HasColumnName("reference_links");
        topic.Property(t => t.Title).HasColumnName("title").IsRequired();
        topic.Property(t => t.Priority).HasColumnName("priority");
        topic.Property(t => t.Index).HasColumnName("index");
        Json(topic.Property(t => t.Labels)).HasColumnName("labels");
        topic.Property(t => t.CreationDate).HasColumnName("creation_date");
        topic.Property(t => t.CreationAuthor).HasColumnName("creation_author");
        topic.Property(t => t.ModifiedDate).HasColumnName("modified_date");
        topic.Property(t => t.ModifiedAuthor).HasColumnName("modified_author");
        topic.Property(t => t.AssignedTo).HasColumnName("assigned_to");
        topic.Property(t => t.Stage).HasColumnName("stage");
        topic.Property(t => t.Description).HasColumnName("description");
        topic.Property(t => t.DueDate).HasColumnName("due_date");
        topic.Property(t => t.SnippetType).HasColumnName("snippet_type");
        topic.Property(t => t.SnippetIsExternal).HasColumnName("snippet_is_external");
        topic.Property(t => t.SnippetReference).HasColumnName("snippet_reference");
        topic.Property(t => t.SnippetReferenceSchema).HasColumnName("snippet_reference_schema");
        topic.Property(t => t.SnippetContentType).HasColumnName("snippet_content_type");
        Json(topic.Property(t => t.Files)).HasColumnName("files");
        Json(topic.Property(t => t.RelatedTopics)).HasColumnName("related_topics");
        topic.Property(t => t.AcceptedAt).HasColumnName("accepted_at");
        topic.Property(t => t.DoneAt).HasColumnName("done_at");
        topic.Property(t => t.WithdrawnAt).HasColumnName("withdrawn_at");
        topic.Property(t => t.DeletedAt).HasColumnName("deleted_at");
        topic.Property(t => t.TargetNodeId).HasColumnName("target_node_id");
        topic.Property(t => t.TargetResolution).HasColumnName("target_resolution");
        topic.Property(t => t.StateNodeId).HasColumnName("state_node_id");
        topic.Property(t => t.TaskNodeId).HasColumnName("task_node_id");
        topic.Property(t => t.Version).HasColumnName("version").IsConcurrencyToken();
        topic.HasIndex(t => new { t.ProjectId, t.Number }).IsUnique();
        topic.HasIndex(t => new { t.ProjectId, t.ServerAssignedId }).IsUnique();
        topic.HasIndex(t => t.TargetNodeId);

        var comment = modelBuilder.Entity<BcfComment>();
        comment.ToTable("bcf_comment");
        comment.HasKey(c => c.Guid);
        comment.Property(c => c.Guid).HasColumnName("guid");
        comment.Property(c => c.TopicGuid).HasColumnName("topic_guid");
        comment.Property(c => c.Date).HasColumnName("date");
        comment.Property(c => c.Author).HasColumnName("author");
        comment.Property(c => c.Text).HasColumnName("comment");
        comment.Property(c => c.ViewpointGuid).HasColumnName("viewpoint_guid");
        comment.Property(c => c.ReplyToCommentGuid).HasColumnName("reply_to_comment_guid");
        comment.Property(c => c.ModifiedDate).HasColumnName("modified_date");
        comment.Property(c => c.ModifiedAuthor).HasColumnName("modified_author");
        comment.Property(c => c.DeletedAt).HasColumnName("deleted_at");
        comment.HasIndex(c => c.TopicGuid);

        var viewpoint = modelBuilder.Entity<BcfViewpoint>();
        viewpoint.ToTable("bcf_viewpoint");
        viewpoint.HasKey(v => v.Guid);
        viewpoint.Property(v => v.Guid).HasColumnName("guid");
        viewpoint.Property(v => v.TopicGuid).HasColumnName("topic_guid");
        viewpoint.Property(v => v.Index).HasColumnName("index");
        viewpoint.Property(v => v.CreatedAt).HasColumnName("created_at");
        viewpoint.Property(v => v.CreatedBy).HasColumnName("created_by");
        viewpoint.Property(v => v.OrthogonalCamera).HasColumnName("orthogonal_camera").HasColumnType("jsonb");
        viewpoint.Property(v => v.PerspectiveCamera).HasColumnName("perspective_camera").HasColumnType("jsonb");
        viewpoint.Property(v => v.Lines).HasColumnName("lines").HasColumnType("jsonb");
        viewpoint.Property(v => v.ClippingPlanes).HasColumnName("clipping_planes").HasColumnType("jsonb");
        viewpoint.Property(v => v.Components).HasColumnName("components").HasColumnType("jsonb");
        viewpoint.Property(v => v.SnapshotType).HasColumnName("snapshot_type");
        viewpoint.Property(v => v.SnapshotObjectKey).HasColumnName("snapshot_object_key");
        viewpoint.Property(v => v.DeletedAt).HasColumnName("deleted_at");
        viewpoint.HasIndex(v => v.TopicGuid);
        viewpoint.HasMany(v => v.Bitmaps).WithOne().HasForeignKey(b => b.ViewpointGuid).OnDelete(DeleteBehavior.Cascade);

        var bitmap = modelBuilder.Entity<BcfBitmap>();
        bitmap.ToTable("bcf_bitmap");
        bitmap.HasKey(b => b.Guid);
        bitmap.Property(b => b.Guid).HasColumnName("guid");
        bitmap.Property(b => b.ViewpointGuid).HasColumnName("viewpoint_guid");
        bitmap.Property(b => b.Order).HasColumnName("order");
        bitmap.Property(b => b.BitmapType).HasColumnName("bitmap_type");
        bitmap.Property(b => b.ObjectKey).HasColumnName("object_key");
        bitmap.Property(b => b.Placement).HasColumnName("placement").HasColumnType("jsonb");
        bitmap.Property(b => b.Height).HasColumnName("height");

        var document = modelBuilder.Entity<BcfDocument>();
        document.ToTable("bcf_document");
        document.HasKey(d => d.Guid);
        document.Property(d => d.Guid).HasColumnName("guid");
        document.Property(d => d.ProjectId).HasColumnName("project_id");
        document.Property(d => d.TopicGuid).HasColumnName("topic_guid");
        document.Property(d => d.Filename).HasColumnName("filename");
        document.Property(d => d.Description).HasColumnName("description");
        document.Property(d => d.ContentType).HasColumnName("content_type");
        document.Property(d => d.Size).HasColumnName("size");
        document.Property(d => d.Bucket).HasColumnName("bucket");
        document.Property(d => d.ObjectKey).HasColumnName("object_key");
        document.Property(d => d.CreatedAt).HasColumnName("created_at");
        document.Property(d => d.CreatedBy).HasColumnName("created_by");
        document.HasIndex(d => d.TopicGuid);

        var reference = modelBuilder.Entity<BcfDocumentReference>();
        reference.ToTable("bcf_document_reference");
        reference.HasKey(r => r.Guid);
        reference.Property(r => r.Guid).HasColumnName("guid");
        reference.Property(r => r.TopicGuid).HasColumnName("topic_guid");
        reference.Property(r => r.DocumentGuid).HasColumnName("document_guid");
        reference.Property(r => r.Url).HasColumnName("url");
        reference.Property(r => r.Description).HasColumnName("description");
        reference.HasIndex(r => r.TopicGuid);

        var bcfEvent = modelBuilder.Entity<BcfEvent>();
        bcfEvent.ToTable("bcf_event");
        bcfEvent.HasKey(e => e.Id);
        bcfEvent.Property(e => e.Id).HasColumnName("id").UseIdentityAlwaysColumn();
        bcfEvent.Property(e => e.ProjectId).HasColumnName("project_id");
        bcfEvent.Property(e => e.TopicGuid).HasColumnName("topic_guid");
        bcfEvent.Property(e => e.CommentGuid).HasColumnName("comment_guid");
        bcfEvent.Property(e => e.Date).HasColumnName("date");
        bcfEvent.Property(e => e.Author).HasColumnName("author");
        Json(bcfEvent.Property(e => e.Actions)).HasColumnName("actions");
        bcfEvent.HasIndex(e => new { e.ProjectId, e.TopicGuid });

        var outbox = modelBuilder.Entity<OutboxMessage>();
        outbox.ToTable("outbox_message");
        outbox.HasKey(o => o.Id);
        outbox.Property(o => o.Id).HasColumnName("id").UseIdentityAlwaysColumn();
        outbox.Property(o => o.Group).HasColumnName("group_id");
        outbox.Property(o => o.UseCaseId).HasColumnName("use_case_id");
        outbox.Property(o => o.EventType).HasColumnName("event_type");
        outbox.Property(o => o.Payload).HasColumnName("payload").HasColumnType("jsonb");
        outbox.Property(o => o.TopicGuid).HasColumnName("topic_guid");
        outbox.Property(o => o.CreatedAt).HasColumnName("created_at");
        outbox.Property(o => o.Attempts).HasColumnName("attempts");
        outbox.Property(o => o.LastError).HasColumnName("last_error");
        outbox.Property(o => o.SentAt).HasColumnName("sent_at");
        outbox.Property(o => o.BatchId).HasColumnName("batch_id");
        outbox.HasIndex(o => o.SentAt);
    }

    private static void ConfigureProjection(ModelBuilder modelBuilder)
    {
        // The state topics of the assigned use cases, kept by Gaeco.Graph.Projection.
        modelBuilder.ApplyGraphProjection(tablePrefix: "graph_");

        // The names of the use cases, kept by Gaeco.UseCase.Projection.
        modelBuilder.ApplyUseCaseProjection(tablePrefix: "usecase_");

        var checkpoint = modelBuilder.Entity<ConsumerCheckpoint>();
        checkpoint.ToTable("consumer_checkpoint");
        checkpoint.HasKey(c => new { c.ConsumerGroup, c.Topic, c.Partition });
        checkpoint.Property(c => c.ConsumerGroup).HasColumnName("consumer_group");
        checkpoint.Property(c => c.Topic).HasColumnName("topic");
        checkpoint.Property(c => c.Partition).HasColumnName("partition");
        checkpoint.Property(c => c.NextOffset).HasColumnName("next_offset");
        checkpoint.Property(c => c.UpdatedAt).HasColumnName("updated_at");

        var file = modelBuilder.Entity<IfcFile>();
        file.ToTable("ifc_file");
        file.HasKey(f => f.Id);
        file.Property(f => f.Id).HasColumnName("id");
        file.Property(f => f.UseCaseId).HasColumnName("use_case_id");
        file.Property(f => f.BuildingNodeId).HasColumnName("building_node_id");
        file.Property(f => f.Name).HasColumnName("name");
        file.Property(f => f.Trade).HasColumnName("trade");
        file.Property(f => f.Bucket).HasColumnName("bucket");
        file.Property(f => f.ObjectKey).HasColumnName("object_key");
        file.Property(f => f.FileNodeId).HasColumnName("file_node_id");
        file.Property(f => f.Etag).HasColumnName("etag");
        file.Property(f => f.UpdatedAt).HasColumnName("updated_at");
        file.HasIndex(f => new { f.UseCaseId, f.BuildingNodeId });
    }

    /// <summary>A list or object stored as jsonb, compared by its serialized form.</summary>
    private static PropertyBuilder<T> Json<T>(PropertyBuilder<T> property) where T : class, new() =>
        property
            .HasColumnType("jsonb")
            .HasConversion(
                v => JsonSerializer.Serialize(v, JsonOptions),
                v => JsonSerializer.Deserialize<T>(v, JsonOptions) ?? new T(),
                new ValueComparer<T>(
                    (a, b) => JsonSerializer.Serialize(a, JsonOptions) == JsonSerializer.Serialize(b, JsonOptions),
                    v => JsonSerializer.Serialize(v, JsonOptions).GetHashCode(),
                    v => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, JsonOptions), JsonOptions)!));

    private static readonly JsonSerializerOptions JsonOptions = new();
}
