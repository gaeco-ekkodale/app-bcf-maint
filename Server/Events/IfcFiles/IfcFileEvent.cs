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

namespace Gaeco.BcfMaint.Events.IfcFiles;

/// <summary>
/// The file of one IFC upload on <c>ekkodale.gaeco.app-ifc-importer.public.files</c> (IFC importer, client <c>app-ifc-importer</c>):
/// compacted, key = the upload id, <c>ce_type</c> <see cref="Upserted"/> with the full state, a tombstone
/// (<see cref="Deleted"/>) when the upload is removed.
/// </summary>
public sealed class IfcFileEvent
{
    /// <summary>The topic.</summary>
    public const string Topic = "ekkodale.gaeco.app-ifc-importer.public.files";

    /// <summary>The CloudEvents type header.</summary>
    public const string TypeHeader = "ce_type";

    /// <summary>The full state of an upload's file.</summary>
    public const string Upserted = "IfcFileUpserted";

    /// <summary>The upload was removed (tombstone).</summary>
    public const string Deleted = "IfcFileDeleted";

    /// <summary>The upload; the same as the key.</summary>
    public string? ImportSourceId { get; set; }

    public string UseCaseId { get; set; } = string.Empty;

    /// <summary>The graph node of the building the model belongs to.</summary>
    public string BuildingNodeId { get; set; } = string.Empty;

    public string? ProjectCode { get; set; }

    public string? Trade { get; set; }

    /// <summary>The file name.</summary>
    public string? Name { get; set; }

    public string? Bucket { get; set; }

    public string? ObjectKey { get; set; }

    public string? Etag { get; set; }

    public string? ContentType { get; set; }

    /// <summary>
    /// The upload's file reference node (<c>mont:IfcFileResource</c>), absent when it has none. Its
    /// <c>mont:isAbout</c> points at the IfcProject of the model, whose GlobalId is the BCF ifc_project.
    /// </summary>
    public string? FileNodeId { get; set; }

    /// <summary>Reads the PascalCase body; unknown properties are skipped.</summary>
    public static IfcFileEvent? Parse(string json) =>
        JsonSerializer.Deserialize<IfcFileEvent>(json, Options);

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };
}
