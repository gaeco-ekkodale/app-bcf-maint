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
/// A node of a use case graph as its state topic shows it (read through Gaeco.Graph.Projection).
/// </summary>
public class ProjectedNode
{
    public Guid Id { get; set; }

    /// <summary>The guideline class identifier, e.g. <c>.../ifc/4.3/class/IfcDoor</c>.</summary>
    public string ClassificationIdentifier { get; set; } = string.Empty;

    /// <summary>Derived from the property whose identifier ends in <c>/Name</c>.</summary>
    public string? Name { get; set; }

    /// <summary>Derived from the property whose identifier ends in <c>/GlobalId</c>.</summary>
    public string? IfcGlobalId { get; set; }

    /// <summary>All current values, keyed by the guideline property identifier.</summary>
    public Dictionary<string, string> Properties { get; set; } = new(StringComparer.Ordinal);
}
