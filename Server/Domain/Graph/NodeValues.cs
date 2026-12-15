// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

namespace Gaeco.BcfMaint.Domain.Graph;

/// <summary>Reads the well-known values out of the property map of a node.</summary>
public static class NodeValues
{
    /// <summary>
    /// The node name: the first non-empty value (ordinal key order) of a property whose identifier
    /// ends in <c>/Name</c> - the same rule the InstanceService uses to name instances.
    /// </summary>
    public static string? Name(IReadOnlyDictionary<string, string> properties) =>
        FirstBySegment(properties, "Name");

    /// <summary>The IFC GlobalId: the value of a property whose identifier ends in <c>/GlobalId</c>.</summary>
    public static string? IfcGlobalId(IReadOnlyDictionary<string, string> properties) =>
        FirstBySegment(properties, "GlobalId");

    /// <summary>The last segment of an IRI (after the last slash or hash).</summary>
    public static string LocalName(string? iri)
    {
        if (string.IsNullOrEmpty(iri))
            return string.Empty;
        var cut = iri.LastIndexOfAny(['/', '#']);
        return cut < 0 ? iri : iri[(cut + 1)..];
    }

    private static string? FirstBySegment(IReadOnlyDictionary<string, string> properties, string segment)
    {
        foreach (var property in properties.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(property.Value))
                continue;
            var slash = property.Key.LastIndexOf('/');
            var last = slash < 0 ? property.Key : property.Key[(slash + 1)..];
            if (last.Equals(segment, StringComparison.OrdinalIgnoreCase))
                return property.Value.Trim();
        }

        return null;
    }
}
