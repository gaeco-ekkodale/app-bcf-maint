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
using Gaeco.BcfMaint.Api.Bcf;
using Gaeco.BcfMaint.Api.Bcf.Generated;
using Gaeco.BcfMaint.Api.Storage;
using Gaeco.BcfMaint.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace Gaeco.BcfMaint.Api.Services;

/// <summary>
/// Viewpoint services (3.5, PBI 9989): cameras, lines, clipping planes, bitmaps, snapshot and components.
/// Viewpoints are immutable (no PUT); snapshot and bitmaps lie in gaeco-s3. A viewpoint added to a topic
/// that is linked to its building may give the link node its element (E3).
/// </summary>
public sealed class ViewpointService(BcfContext context, IObjectStorage storage, GraphLinkService graphLink)
{
    public async Task<IReadOnlyList<Viewpoint_GET>> ListAsync(string version, string projectId, string topicId, bool includeAuthorization,
        CancellationToken cancellationToken)
    {
        var (_, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        var viewpoints = await context.Db.Viewpoints.AsNoTracking().Include(v => v.Bitmaps)
            .Where(v => v.TopicGuid == topic.Guid && v.DeletedAt == null)
            .OrderBy(v => v.Index ?? int.MaxValue).ThenBy(v => v.CreatedAt)
            .ToListAsync(cancellationToken);
        return [.. viewpoints.Select(v => ToDto(v, includeAuthorization))];
    }

    public async Task<Viewpoint_GET> GetAsync(string version, string projectId, string topicId, string viewpointId, bool includeAuthorization,
        CancellationToken cancellationToken) =>
        ToDto(await ViewpointAsync(version, projectId, topicId, viewpointId, cancellationToken), includeAuthorization);

    public async Task<Viewpoint_GET> CreateAsync(string version, string projectId, string topicId, Viewpoint_POST body, CancellationToken cancellationToken)
    {
        var (project, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        context.RequireTopic(BcfActions.CreateViewpoint);
        var viewpoint = await AddAsync(project, topic, body, cancellationToken);
        await graphLink.OnViewpointAddedAsync(project, topic, body.Components, cancellationToken);
        await context.Db.SaveChangesAsync(cancellationToken);
        return ToDto(viewpoint, includeAuthorization: false);
    }

    /// <summary>
    /// Validates and stages a viewpoint without saving (also used when a topic is created together with
    /// its viewpoint by the MFE or the BCF-XML import).
    /// </summary>
    public async Task<BcfViewpoint> AddAsync(BcfProject project, BcfTopic topic, Viewpoint_POST body, CancellationToken cancellationToken)
    {
        if (body is null)
            throw BcfException.BadRequest("Request body is missing.");

        var hasCamera = body.Orthogonal_camera is not null || body.Perspective_camera is not null;
        if (body.Orthogonal_camera is not null && body.Perspective_camera is not null)
            throw BcfException.BadRequest("A viewpoint has either an orthogonal or a perspective camera, not both.");
        if (!hasCamera && body.Snapshot is null)
            throw BcfException.BadRequest("A viewpoint needs a camera or a snapshot.");
        var hasVisualisation = body.Components is not null || body.Lines is { Count: > 0 } || body.Clipping_planes is { Count: > 0 } || body.Bitmaps is { Count: > 0 };
        if (hasVisualisation && !hasCamera)
            throw BcfException.BadRequest("A viewpoint with components, lines, clipping planes or bitmaps needs a camera.");

        var guid = BcfContext.ParseOptionalGuid(body.Guid, "guid") ?? Guid.NewGuid();
        if (await context.Db.Viewpoints.AnyAsync(v => v.Guid == guid, cancellationToken)
            || context.Db.Viewpoints.Local.Any(v => v.Guid == guid))
            throw BcfException.Conflict($"A viewpoint with guid '{guid}' already exists.");

        var viewpoint = new BcfViewpoint
        {
            Guid = guid,
            TopicGuid = topic.Guid,
            Index = body.Index,
            CreatedAt = context.Now,
            CreatedBy = context.User.Id,
            OrthogonalCamera = Json(body.Orthogonal_camera),
            PerspectiveCamera = Json(body.Perspective_camera),
            Lines = Json(body.Lines),
            ClippingPlanes = Json(body.Clipping_planes),
            Components = Json(body.Components),
        };

        if (body.Snapshot is { } snapshot)
        {
            if (snapshot.Snapshot_data is not { Length: > 0 } data)
                throw BcfException.BadRequest("snapshot.snapshot_data is empty.");
            var type = snapshot.Snapshot_type == Snapshot_POSTSnapshot_type.Jpg ? "jpg" : "png";
            CheckImage(data, type, "snapshot");
            var key = ObjectKeys.Snapshot(project.Id, topic.Guid, guid, type);
            await storage.PutAsync(key, new MemoryStream(data), MediaType(type), cancellationToken);
            viewpoint.SnapshotType = type;
            viewpoint.SnapshotObjectKey = key;
        }

        var order = 0;
        foreach (var bitmap in body.Bitmaps ?? [])
        {
            if (bitmap.Bitmap_data is not { Length: > 0 } data)
                throw BcfException.BadRequest("bitmap_data is empty.");
            var type = bitmap.Bitmap_type == Bitmap_POSTBitmap_type.Jpg ? "jpg" : "png";
            CheckImage(data, type, "bitmap");
            var bitmapGuid = Guid.NewGuid();
            var key = ObjectKeys.Bitmap(project.Id, topic.Guid, guid, bitmapGuid, type);
            await storage.PutAsync(key, new MemoryStream(data), MediaType(type), cancellationToken);
            viewpoint.Bitmaps.Add(new BcfBitmap
            {
                Guid = bitmapGuid,
                ViewpointGuid = guid,
                Order = order++,
                BitmapType = type,
                ObjectKey = key,
                Placement = JsonSerializer.Serialize(new Placement(bitmap.Location, bitmap.Normal, bitmap.Up), BcfJson.Options),
                Height = bitmap.Height,
            });
        }

        context.Db.Viewpoints.Add(viewpoint);
        return viewpoint;
    }

    public async Task DeleteAsync(string version, string projectId, string topicId, string viewpointId, CancellationToken cancellationToken)
    {
        var viewpoint = await ViewpointAsync(version, projectId, topicId, viewpointId, cancellationToken);
        if (!ViewpointActions().Contains(BcfActions.Delete))
            throw BcfException.Forbidden($"The role '{context.User.Role}' may not delete viewpoints.");
        viewpoint.DeletedAt = context.Now;
        await context.Db.SaveChangesAsync(cancellationToken);
    }

    public async Task<(Stream Content, string ContentType)> SnapshotAsync(string version, string projectId, string topicId, string viewpointId,
        CancellationToken cancellationToken)
    {
        var viewpoint = await ViewpointAsync(version, projectId, topicId, viewpointId, cancellationToken);
        if (viewpoint.SnapshotObjectKey is null)
            throw BcfException.NotFound("The viewpoint has no snapshot.");
        return await storage.GetAsync(viewpoint.SnapshotObjectKey, cancellationToken)
               ?? throw BcfException.NotFound("The snapshot file is missing.");
    }

    public async Task<(Stream Content, string ContentType)> BitmapAsync(string version, string projectId, string topicId, string viewpointId,
        string bitmapId, CancellationToken cancellationToken)
    {
        var viewpoint = await ViewpointAsync(version, projectId, topicId, viewpointId, cancellationToken);
        var id = BcfContext.ParseGuid(bitmapId, "Bitmap");
        var bitmap = viewpoint.Bitmaps.FirstOrDefault(b => b.Guid == id) ?? throw BcfException.NotFound($"Bitmap '{bitmapId}' not found.");
        return await storage.GetAsync(bitmap.ObjectKey, cancellationToken) ?? throw BcfException.NotFound("The bitmap file is missing.");
    }

    public async Task<Components> ComponentsAsync(string version, string projectId, string topicId, string viewpointId, CancellationToken cancellationToken)
    {
        var viewpoint = await ViewpointAsync(version, projectId, topicId, viewpointId, cancellationToken);
        return GraphLinkService.ReadComponents(viewpoint.Components) ?? new Components();
    }

    private async Task<BcfViewpoint> ViewpointAsync(string version, string projectId, string topicId, string viewpointId, CancellationToken cancellationToken)
    {
        var (_, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        var id = BcfContext.ParseGuid(viewpointId, "Viewpoint");
        return await context.Db.Viewpoints.Include(v => v.Bitmaps)
                   .FirstOrDefaultAsync(v => v.Guid == id && v.TopicGuid == topic.Guid && v.DeletedAt == null, cancellationToken)
               ?? throw BcfException.NotFound($"Viewpoint '{viewpointId}' not found.");
    }

    /// <summary>Operators may delete viewpoints (viewpoint_actions has only "delete").</summary>
    private IReadOnlyList<string> ViewpointActions() => context.MayTopic(BcfActions.Delete) ? [BcfActions.Delete] : [];

    private Viewpoint_GET ToDto(BcfViewpoint viewpoint, bool includeAuthorization) => new()
    {
        Guid = viewpoint.Guid.ToString("D"),
        Index = viewpoint.Index,
        Orthogonal_camera = Read<Orthogonal_camera>(viewpoint.OrthogonalCamera),
        Perspective_camera = Read<Perspective_camera>(viewpoint.PerspectiveCamera),
        Lines = Read<List<Line>>(viewpoint.Lines),
        Clipping_planes = Read<List<Clipping_plane>>(viewpoint.ClippingPlanes),
        Bitmaps = [.. viewpoint.Bitmaps.OrderBy(b => b.Order).Select(b =>
        {
            var placement = JsonSerializer.Deserialize<Placement>(b.Placement, BcfJson.Options);
            return new Bitmap_GET
            {
                Guid = b.Guid.ToString("D"),
                Bitmap_type = b.BitmapType == "jpg" ? Bitmap_GETBitmap_type.Jpg : Bitmap_GETBitmap_type.Png,
                Location = placement?.Location,
                Normal = placement?.Normal,
                Up = placement?.Up,
                Height = b.Height,
            };
        })],
        Snapshot = viewpoint.SnapshotType is null
            ? null
            : new Snapshot_GET { Snapshot_type = viewpoint.SnapshotType == "jpg" ? Snapshot_GETSnapshot_type.Jpg : Snapshot_GETSnapshot_type.Png },
        Authorization = includeAuthorization
            ? new Authorization4 { Viewpoint_actions = ProjectService.Actions<Viewpoint_actions, Anonymous4>(ViewpointActions()) }
            : null,
    };

    private static string? Json<T>(T? value) where T : class =>
        value is null ? null : JsonSerializer.Serialize(value, BcfJson.Options);

    private static T? Read<T>(string? json) where T : class =>
        string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<T>(json, BcfJson.Options);

    private static string MediaType(string type) => type == "jpg" ? "image/jpeg" : "image/png";

    /// <summary>Checks the magic bytes, so a client cannot store arbitrary content as an image.</summary>
    private static void CheckImage(byte[] data, string type, string what)
    {
        var png = data.Length > 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47;
        var jpg = data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF;
        if ((type == "png" && !png) || (type == "jpg" && !jpg))
            throw BcfException.BadRequest($"{what} data is not a {type} image.");
    }

    private sealed record Placement(Location? Location, Direction? Normal, Direction? Up);
}
