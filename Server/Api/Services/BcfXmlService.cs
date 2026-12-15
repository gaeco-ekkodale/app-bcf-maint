// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.IO.Compression;
using System.Text.Json.Serialization;
using Bcf.Core;
using Bcf.Core.Geometry;
using BcfClippingPlane = Bcf.Core.Model.BcfClippingPlane;
using BcfComponent = Bcf.Core.Model.BcfComponent;
using BcfFile = Bcf.Core.Model.BcfFile;
using BcfOrthogonalCamera = Bcf.Core.Model.BcfOrthogonalCamera;
using BcfPerspectiveCamera = Bcf.Core.Model.BcfPerspectiveCamera;
using BcfViewSetupHints = Bcf.Core.Model.BcfViewSetupHints;
using BcfVisibility = Bcf.Core.Model.BcfVisibility;
using Bcf.Core.Serialization;
using Gaeco.BcfMaint.Api.Bcf;
using Gaeco.BcfMaint.Api.Bcf.Generated;
using Gaeco.BcfMaint.Api.Storage;
using Gaeco.BcfMaint.Domain.Models;
using Microsoft.EntityFrameworkCore;
using XmlTopic = Bcf.Core.Model.BcfTopic;
using XmlViewpoint = Bcf.Core.Model.BcfViewpoint;

namespace Gaeco.BcfMaint.Api.Services;

public sealed record ImportedTopic(
    [property: JsonPropertyName("guid")] string Guid,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("result")] string Result,
    [property: JsonPropertyName("message")] string? Message);

public sealed record ImportReport(
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("imported")] int Imported,
    [property: JsonPropertyName("skipped")] int Skipped,
    [property: JsonPropertyName("rejected")] int Rejected,
    [property: JsonPropertyName("topics")] IReadOnlyList<ImportedTopic> Topics,
    [property: JsonPropertyName("warnings")] IReadOnlyList<string> Warnings);

/// <summary>
/// BCF-XML 3.0 and 2.1 import/export per project (A3, PBI 9993) with BimZen.Bcf.Core (MIT, no dependencies).
/// Imported topics go through the same services as API topics: validation against the extensions, the
/// status set, events and the graph link (T6). Each topic is its own transaction; an invalid topic is
/// reported and the others are imported. The file sets statuses and authors, so only roles with the project
/// action update (operators) import.
/// Not carried by the library model and therefore not part of the roundtrip: viewpoint lines and bitmaps,
/// BIM snippets, document references and documents (docs/developer/02-interfaces.md).
/// </summary>
public sealed class BcfXmlService(
    BcfContext context,
    TopicService topics,
    CommentService comments,
    ViewpointService viewpoints,
    IObjectStorage storage,
    ILogger<BcfXmlService> logger)
{
    /// <summary>The most bytes one archive entry may unpack to; markups and snapshots stay far below.</summary>
    internal const long MaxEntryBytes = 32L << 20;

    /// <summary>The most bytes all entries of an archive may unpack to together.</summary>
    internal const long MaxArchiveBytes = 256L << 20;

    /// <summary>The most entries of an archive.</summary>
    internal const int MaxEntries = 20_000;

    /// <param name="bcfzip">The .bcfzip as a seekable stream.</param>
    public async Task<ImportReport> ImportAsync(string projectId, Stream bcfzip, CancellationToken cancellationToken)
    {
        var project = await context.ProjectAsync(projectId, cancellationToken);
        context.RequireProject(BcfActions.CreateTopic);
        // The file brings statuses and authors of its own, set without the importer's role (ApplyImportedStatusAsync).
        if (!context.MayProject(BcfActions.Update))
            throw BcfException.Forbidden($"The role '{context.User.Role}' may not import BCF-XML: the file sets statuses and authors, "
                                         + $"which needs the project action '{BcfActions.Update}'.");

        BcfReadResult read;
        try
        {
            CheckUnpackedSize(bcfzip);
            read = BcfArchiveReader.Read(bcfzip);
        }
        catch (Exception exception) when (exception is InvalidDataException or System.Xml.XmlException or FormatException or IOException)
        {
            throw BcfException.BadRequest($"Not a readable BCF-XML archive: {exception.Message}");
        }

        var results = new List<ImportedTopic>();
        var created = new List<(XmlTopic Xml, Guid Guid)>();
        foreach (var topic in read.Topics)
        {
            if (await context.Db.Topics.AnyAsync(t => t.Guid == topic.Guid, cancellationToken))
            {
                results.Add(new ImportedTopic(topic.Guid.ToString("D"), topic.Title, "skipped", "A topic with this guid exists already."));
                continue;
            }

            try
            {
                await ImportTopicAsync(project, topic, cancellationToken);
                created.Add((topic, topic.Guid));
                results.Add(new ImportedTopic(topic.Guid.ToString("D"), topic.Title, "imported", null));
            }
            catch (BcfException exception)
            {
                context.Db.ChangeTracker.Clear();
                await RemovePartialAsync(topic.Guid, cancellationToken);
                results.Add(new ImportedTopic(topic.Guid.ToString("D"), topic.Title, "rejected", exception.Message));
                logger.LogWarning("BCF-XML topic {Guid} rejected: {Reason}", topic.Guid, exception.Message);
            }
        }

        // Related topics last: they may point at topics further down the file.
        foreach (var (xml, guid) in created.Where(c => c.Xml.RelatedTopics.Count > 0))
        {
            try
            {
                await topics.PutRelatedAsync(BcfContext.SupportedVersion, projectId, guid.ToString(),
                    xml.RelatedTopics.Select(r => new Related_topic_PUT { Related_topic_guid = r.ToString() }), cancellationToken);
            }
            catch (BcfException exception)
            {
                context.Db.ChangeTracker.Clear();
                logger.LogWarning("Related topics of {Guid} not imported: {Reason}", guid, exception.Message);
            }
        }

        return new ImportReport(read.Version.ToVersionId(), results.Count(r => r.Result == "imported"), results.Count(r => r.Result == "skipped"),
            results.Count(r => r.Result == "rejected"), results, [.. read.Warnings.Select(w => w.ToString() ?? string.Empty)]);
    }

    private async Task ImportTopicAsync(BcfProject project, XmlTopic xml, CancellationToken cancellationToken)
    {
        var post = new Topic_POST
        {
            Guid = xml.Guid.ToString("D"),
            Topic_type = xml.TopicType,
            Title = xml.Title,
            Priority = xml.Priority,
            Index = xml.Index,
            Labels = [.. xml.Labels ?? []],
            Reference_links = [.. xml.ReferenceLinks ?? []],
            Assigned_to = xml.AssignedTo,
            Stage = xml.Stage,
            Description = xml.Description,
            Due_date = xml.DueDate is { } due ? BcfContext.Format(due) : null,
        };

        var projectId = project.Id.ToString();
        await topics.CreateAsync(BcfContext.SupportedVersion, projectId, post, cancellationToken, async topic =>
        {
            topic.CreationDate = xml.CreationDate == default ? topic.CreationDate : xml.CreationDate.ToUniversalTime();
            topic.CreationAuthor = string.IsNullOrWhiteSpace(xml.CreationAuthor) ? topic.CreationAuthor : xml.CreationAuthor;
            topic.Files = [.. (xml.Files ?? []).Select(f => new TopicFile
            {
                IfcProject = f.IfcProject,
                IfcSpatialStructureElement = f.IfcSpatialStructureElement,
                Filename = f.Filename,
                Date = f.Date,
                Reference = f.Reference,
            })];

            var components = new List<Components?>();
            foreach (var viewpoint in xml.Viewpoints ?? [])
            {
                var body = ToPost(viewpoint);
                if (body is null)
                    continue;
                await viewpoints.AddAsync(project, topic, body, cancellationToken);
                components.Add(body.Components);
            }

            return components;
        });

        var stored = await context.Db.Topics.FirstAsync(t => t.Guid == xml.Guid, cancellationToken);
        foreach (var comment in (xml.Comments ?? []).OrderBy(c => c.Date))
        {
            await comments.CreateAsync(BcfContext.SupportedVersion, projectId, xml.Guid.ToString(),
                new Comment_POST { Comment = string.IsNullOrWhiteSpace(comment.Text) ? "-" : comment.Text, Viewpoint_guid = comment.ViewpointGuid?.ToString("D") },
                cancellationToken, (comment.Guid, comment.Date, string.IsNullOrWhiteSpace(comment.Author) ? context.User.Id : comment.Author));
        }

        await topics.ApplyImportedStatusAsync(project, stored, xml.TopicStatus, cancellationToken);
    }

    /// <summary>
    /// Unpacks every entry once without keeping it: BcfArchiveReader holds the entries in memory, so an
    /// archive that unpacks to far more than it weighs (zip bomb) is rejected before it is read.
    /// </summary>
    private static void CheckUnpackedSize(Stream bcfzip)
    {
        var start = bcfzip.Position;
        using (var zip = new ZipArchive(bcfzip, ZipArchiveMode.Read, leaveOpen: true))
        {
            if (zip.Entries.Count > MaxEntries)
                throw BcfException.BadRequest($"The archive has more than {MaxEntries} entries.");

            var buffer = new byte[81920];
            long total = 0;
            foreach (var entry in zip.Entries)
            {
                using var content = entry.Open();
                long size = 0;
                int read;
                while ((read = content.Read(buffer, 0, buffer.Length)) > 0)
                {
                    size += read;
                    total += read;
                    if (size > MaxEntryBytes || total > MaxArchiveBytes)
                        throw new BcfException(StatusCodes.Status413PayloadTooLarge,
                            $"The archive unpacks to more than {MaxEntryBytes >> 20} MiB per entry or {MaxArchiveBytes >> 20} MiB in total.");
                }
            }
        }

        bcfzip.Position = start;
    }

    /// <summary>A topic rejected after its first save (e.g. done without proof) is removed again, with everything staged for it.</summary>
    private async Task RemovePartialAsync(Guid guid, CancellationToken cancellationToken)
    {
        if (!await context.Db.Topics.AnyAsync(t => t.Guid == guid, cancellationToken))
            return;
        var viewpointIds = await context.Db.Viewpoints.Where(v => v.TopicGuid == guid).Select(v => v.Guid).ToListAsync(cancellationToken);
        context.Db.Bitmaps.RemoveRange(context.Db.Bitmaps.Where(b => viewpointIds.Contains(b.ViewpointGuid)));
        context.Db.Viewpoints.RemoveRange(context.Db.Viewpoints.Where(v => v.TopicGuid == guid));
        context.Db.Comments.RemoveRange(context.Db.Comments.Where(c => c.TopicGuid == guid));
        context.Db.Events.RemoveRange(context.Db.Events.Where(e => e.TopicGuid == guid));
        context.Db.Outbox.RemoveRange(context.Db.Outbox.Where(o => o.TopicGuid == guid && o.SentAt == null));
        context.Db.Topics.RemoveRange(context.Db.Topics.Where(t => t.Guid == guid));
        await context.Db.SaveChangesAsync(cancellationToken);
        context.Db.ChangeTracker.Clear();
    }

    public async Task<(byte[] Content, string FileName)> ExportAsync(string projectId, string version, CancellationToken cancellationToken)
    {
        var project = await context.ProjectAsync(projectId, cancellationToken);
        var bcfVersion = version switch
        {
            "3.0" => BcfVersion.Bcf30,
            "2.1" => BcfVersion.Bcf21,
            _ => throw BcfException.BadRequest("version must be 3.0 or 2.1."),
        };

        var topicRows = await context.Db.Topics.AsNoTracking().Where(t => t.ProjectId == project.Id && t.DeletedAt == null)
            .OrderBy(t => t.Number).ToListAsync(cancellationToken);
        var guids = topicRows.Select(t => t.Guid).ToList();
        var commentRows = await context.Db.Comments.AsNoTracking().Where(c => guids.Contains(c.TopicGuid) && c.DeletedAt == null).ToListAsync(cancellationToken);
        var viewpointRows = await context.Db.Viewpoints.AsNoTracking().Where(v => guids.Contains(v.TopicGuid) && v.DeletedAt == null).ToListAsync(cancellationToken);

        using var buffer = new MemoryStream();
        using (var writer = BcfArchiveWriter.Create(buffer, new BcfWriteOptions
               {
                   Version = bcfVersion,
                   Project = new global::Bcf.Core.Model.BcfProject { ProjectId = project.Id.ToString("D"), Name = project.Name },
                   Author = context.User.Id,
                   IncludeSnapshots = true,
                   ValidateVocabulary = false,
               }))
        {
            foreach (var label in context.Catalog.Extensions.TopicLabel.Labels)
                writer.DeclareLabel(label);

            foreach (var row in topicRows)
            {
                var xml = new XmlTopic
                {
                    Guid = row.Guid,
                    ServerAssignedId = row.ServerAssignedId,
                    TopicType = row.TopicType,
                    TopicStatus = row.TopicStatus,
                    Title = row.Title,
                    Priority = row.Priority,
                    Index = row.Index,
                    CreationDate = row.CreationDate,
                    CreationAuthor = row.CreationAuthor,
                    ModifiedDate = row.ModifiedDate,
                    ModifiedAuthor = row.ModifiedAuthor,
                    DueDate = row.DueDate,
                    AssignedTo = row.AssignedTo,
                    Stage = row.Stage,
                    Description = row.Description,
                };
                foreach (var label in row.Labels)
                    xml.Labels.Add(label);
                foreach (var link in row.ReferenceLinks)
                    xml.ReferenceLinks.Add(link);
                foreach (var related in row.RelatedTopics)
                    xml.RelatedTopics.Add(related);
                foreach (var file in row.Files)
                {
                    xml.Files.Add(new BcfFile
                    {
                        IfcProject = file.IfcProject,
                        IfcSpatialStructureElement = file.IfcSpatialStructureElement,
                        Filename = file.Filename,
                        Date = file.Date,
                        Reference = file.Reference,
                    });
                }

                foreach (var viewpoint in viewpointRows.Where(v => v.TopicGuid == row.Guid).OrderBy(v => v.Index ?? int.MaxValue))
                    xml.Viewpoints.Add(await ToXmlAsync(viewpoint, cancellationToken));

                foreach (var comment in commentRows.Where(c => c.TopicGuid == row.Guid).OrderBy(c => c.Date))
                {
                    xml.Comments.Add(new global::Bcf.Core.Model.BcfComment
                    {
                        Guid = comment.Guid,
                        Date = comment.Date,
                        Author = comment.Author,
                        Text = comment.Text,
                        ViewpointGuid = comment.ViewpointGuid,
                        ModifiedDate = comment.ModifiedDate,
                        ModifiedAuthor = comment.ModifiedAuthor,
                    });
                }

                writer.WriteTopic(xml);
            }

            writer.Complete();
        }

        var safeName = string.Concat(project.Name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        return (buffer.ToArray(), $"{safeName}-bcf{version}.bcfzip");
    }

    private async Task<XmlViewpoint> ToXmlAsync(Gaeco.BcfMaint.Domain.Models.BcfViewpoint row, CancellationToken cancellationToken)
    {
        var view = new XmlViewpoint { Guid = row.Guid, Index = row.Index };
        var perspective = Read<Perspective_camera>(row.PerspectiveCamera);
        var orthogonal = Read<Orthogonal_camera>(row.OrthogonalCamera);
        if (perspective is not null)
        {
            view.Camera = new BcfPerspectiveCamera
            {
                ViewPoint = V(perspective.Camera_view_point),
                Direction = V(perspective.Camera_direction),
                UpVector = V(perspective.Camera_up_vector),
                FieldOfViewDegrees = perspective.Field_of_view,
                AspectRatio = perspective.Aspect_ratio,
            };
        }
        else if (orthogonal is not null)
        {
            view.Camera = new BcfOrthogonalCamera
            {
                ViewPoint = V(orthogonal.Camera_view_point),
                Direction = V(orthogonal.Camera_direction),
                UpVector = V(orthogonal.Camera_up_vector),
                ViewToWorldScale = orthogonal.View_to_world_scale,
                AspectRatio = orthogonal.Aspect_ratio,
            };
        }

        foreach (var plane in Read<List<Clipping_plane>>(row.ClippingPlanes) ?? [])
            view.ClippingPlanes.Add(new BcfClippingPlane { Location = V(plane.Location), Direction = V(plane.Direction) });

        var components = GraphLinkService.ReadComponents(row.Components);
        foreach (var component in components?.Selection ?? [])
            view.Selection.Add(ToXml(component));
        foreach (var coloring in components?.Coloring ?? [])
        {
            if (!global::Bcf.Core.Model.BcfColoring.TryParseHex(coloring.Color, out var color))
                continue;
            foreach (var component in coloring.Components ?? [])
                color.Components.Add(ToXml(component));
            view.Coloring.Add(color);
        }

        if (components?.Visibility is { } visibility)
        {
            view.Visibility = new BcfVisibility
            {
                DefaultVisibility = visibility.Default_visibility,
                Hints = visibility.View_setup_hints is { } hints
                    ? new BcfViewSetupHints
                    {
                        SpacesVisible = hints.Spaces_visible,
                        SpaceBoundariesVisible = hints.Space_boundaries_visible,
                        OpeningsVisible = hints.Openings_visible,
                    }
                    : null,
            };
            foreach (var exception in visibility.Exceptions ?? [])
                view.Visibility.Exceptions.Add(ToXml(exception));
        }

        if (row.SnapshotObjectKey is not null && await storage.GetAsync(row.SnapshotObjectKey, cancellationToken) is { } snapshot)
        {
            await using var content = snapshot.Content;
            using var memory = new MemoryStream();
            await content.CopyToAsync(memory, cancellationToken);
            view.Snapshot = memory.ToArray();
            view.SnapshotFileName = $"snapshot.{row.SnapshotType ?? "png"}";
        }

        return view;
    }

    private static Viewpoint_POST? ToPost(XmlViewpoint xml)
    {
        var post = new Viewpoint_POST { Guid = xml.Guid.ToString("D"), Index = xml.Index };
        switch (xml.Camera)
        {
            case BcfPerspectiveCamera perspective:
                post.Perspective_camera = new Perspective_camera
                {
                    Camera_view_point = P(perspective.ViewPoint),
                    Camera_direction = D(perspective.Direction),
                    Camera_up_vector = D(perspective.UpVector),
                    Field_of_view = perspective.FieldOfViewDegrees,
                    Aspect_ratio = perspective.AspectRatio,
                };
                break;
            case BcfOrthogonalCamera orthogonal:
                post.Orthogonal_camera = new Orthogonal_camera
                {
                    Camera_view_point = P(orthogonal.ViewPoint),
                    Camera_direction = D(orthogonal.Direction),
                    Camera_up_vector = D(orthogonal.UpVector),
                    View_to_world_scale = orthogonal.ViewToWorldScale,
                    Aspect_ratio = orthogonal.AspectRatio,
                };
                break;
        }

        if (xml.Snapshot is { Length: > 0 } snapshot)
        {
            var jpg = snapshot.Length > 2 && snapshot[0] == 0xFF && snapshot[1] == 0xD8;
            post.Snapshot = new Snapshot_POST { Snapshot_type = jpg ? Snapshot_POSTSnapshot_type.Jpg : Snapshot_POSTSnapshot_type.Png, Snapshot_data = snapshot };
        }

        var hasCamera = post.Perspective_camera is not null || post.Orthogonal_camera is not null;
        if (hasCamera)
        {
            post.Clipping_planes = [.. (xml.ClippingPlanes ?? []).Select(c => new Clipping_plane { Location = L(c.Location), Direction = D(c.Direction) })];
            var selection = new Component_list();
            foreach (var component in xml.Selection ?? [])
                selection.Add(ToApi(component));
            post.Components = new Components
            {
                Selection = selection,
                Coloring = [.. (xml.Coloring ?? []).Select(c =>
                {
                    var list = new Component_list();
                    foreach (var component in c.Components ?? [])
                        list.Add(ToApi(component));
                    return new Coloring { Color = c.ToHex(), Components = list };
                })],
                Visibility = xml.Visibility is { } visibility ? ToApi(visibility) : null,
            };
        }

        // A viewpoint without camera and snapshot is invalid in BCF API 3.0; components without camera are dropped.
        return hasCamera || post.Snapshot is not null ? post : null;
    }

    private static Visibility ToApi(BcfVisibility visibility)
    {
        var exceptions = new Component_list();
        foreach (var component in visibility.Exceptions ?? [])
            exceptions.Add(ToApi(component));
        return new Visibility
        {
            Default_visibility = visibility.DefaultVisibility,
            Exceptions = exceptions,
            View_setup_hints = visibility.Hints is { } hints
                ? new View_setup_hints { Spaces_visible = hints.SpacesVisible, Space_boundaries_visible = hints.SpaceBoundariesVisible, Openings_visible = hints.OpeningsVisible }
                : null,
        };
    }

    private static Component ToApi(BcfComponent component) => new()
    {
        Ifc_guid = component.IfcGuid,
        Originating_system = component.OriginatingSystem,
        Authoring_tool_id = component.AuthoringToolId,
    };

    private static BcfComponent ToXml(Component component) => new()
    {
        IfcGuid = component.Ifc_guid,
        OriginatingSystem = component.Originating_system,
        AuthoringToolId = component.Authoring_tool_id,
    };

    private static Vector3 V(Point? p) => p is null ? Vector3.Zero : new Vector3(p.X, p.Y, p.Z);

    private static Vector3 V(Direction? d) => d is null ? Vector3.Zero : new Vector3(d.X, d.Y, d.Z);

    private static Vector3 V(Location? l) => l is null ? Vector3.Zero : new Vector3(l.X, l.Y, l.Z);

    private static Point P(Vector3? v) => new() { X = v?.X ?? 0, Y = v?.Y ?? 0, Z = v?.Z ?? 0 };

    private static Direction D(Vector3? v) => new() { X = v?.X ?? 0, Y = v?.Y ?? 0, Z = v?.Z ?? 0 };

    private static Location L(Vector3? v) => new() { X = v?.X ?? 0, Y = v?.Y ?? 0, Z = v?.Z ?? 0 };

    private static T? Read<T>(string? json) where T : class =>
        string.IsNullOrWhiteSpace(json) ? null : System.Text.Json.JsonSerializer.Deserialize<T>(json, BcfJson.Options);
}
