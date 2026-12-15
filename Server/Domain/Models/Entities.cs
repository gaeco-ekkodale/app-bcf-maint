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

/// <summary>A relation of a use case graph: subject -propertyUri-> object.</summary>
public class ProjectedEdge
{
    public Guid SubjectId { get; set; }

    public string PropertyUri { get; set; } = string.Empty;

    public Guid ObjectId { get; set; }
}

/// <summary>The next offset of the IFC file reader per consumer group, topic and partition (auto-commit is off).</summary>
public class ConsumerCheckpoint
{
    public required string ConsumerGroup { get; init; }

    public required string Topic { get; init; }

    public int Partition { get; init; }

    /// <summary>One past the last handled message.</summary>
    public long NextOffset { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>The file of an IFC upload on <c>ekkodale.gaeco.app-ifc-importer.public.files</c>.</summary>
public class IfcFile
{
    /// <summary>The import source id of the IFC importer (message key).</summary>
    public Guid Id { get; set; }

    public string UseCaseId { get; set; } = string.Empty;

    /// <summary>The IBPDI building node the model belongs to.</summary>
    public Guid BuildingNodeId { get; set; }

    public string? Name { get; set; }

    public string? Trade { get; set; }

    public string? Bucket { get; set; }

    public string? ObjectKey { get; set; }

    /// <summary>The <c>mont:IfcFileResource</c> node of the upload, when the importer announced it.</summary>
    public Guid? FileNodeId { get; set; }

    public string? Etag { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
