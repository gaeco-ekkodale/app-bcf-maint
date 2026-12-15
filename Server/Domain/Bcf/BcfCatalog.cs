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
using System.Text.Json.Serialization;

namespace Gaeco.BcfMaint.Domain.Bcf;

/// <summary>One value of an extension list: a stable code and the label BCF clients see.</summary>
public sealed class CatalogItem
{
    [JsonPropertyName("code")]
    public string Code { get; init; } = string.Empty;

    [JsonPropertyName("label")]
    public string Label { get; init; } = string.Empty;

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    /// <summary>topic_type: creates a maint:FailureEvent and a state (BR-10).</summary>
    [JsonPropertyName("failure")]
    public bool Failure { get; init; }

    /// <summary>topic_type: acceptance creates IfcTask + IfcProjectOrder (A6: not for information).</summary>
    [JsonPropertyName("creates_order")]
    public bool CreatesOrder { get; init; }

    /// <summary>topic_status: the status of a new topic.</summary>
    [JsonPropertyName("initial")]
    public bool Initial { get; init; }

    /// <summary>topic_status: the request is still open (BR-13 counts open fault requests).</summary>
    [JsonPropertyName("open")]
    public bool Open { get; init; }

    /// <summary>priority: a fault with this priority sets maint:FailedState instead of maint:DegradedState.</summary>
    [JsonPropertyName("failed_state")]
    public bool FailedState { get; init; }
}

public sealed class CatalogList
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("items")]
    public List<CatalogItem> Items { get; init; } = [];

    public CatalogItem? ByLabel(string? label) =>
        label is null ? null : Items.FirstOrDefault(i => string.Equals(i.Label, label, StringComparison.Ordinal));

    public CatalogItem? ByCode(string? code) =>
        code is null ? null : Items.FirstOrDefault(i => string.Equals(i.Code, code, StringComparison.Ordinal));

    /// <summary>Accepts the label (what BCF clients send) and, leniently, the code.</summary>
    public CatalogItem? Find(string? value) => ByLabel(value) ?? ByCode(value);

    public IReadOnlyList<string> Labels => [.. Items.Select(i => i.Label)];
}

public sealed class CatalogExtensions
{
    [JsonPropertyName("topic_type")]
    public CatalogList TopicType { get; init; } = new();

    [JsonPropertyName("topic_status")]
    public CatalogList TopicStatus { get; init; } = new();

    [JsonPropertyName("topic_label")]
    public CatalogList TopicLabel { get; init; } = new();

    [JsonPropertyName("stage")]
    public CatalogList Stage { get; init; } = new();

    [JsonPropertyName("priority")]
    public CatalogList Priority { get; init; } = new();
}

public sealed class CatalogProperty
{
    [JsonPropertyName("local")]
    public string Local { get; init; } = string.Empty;

    [JsonPropertyName("iri")]
    public string Iri { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; init; } = "string";

    [JsonPropertyName("required")]
    public bool Required { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }
}

public sealed class CatalogClassification
{
    [JsonPropertyName("iri")]
    public string Iri { get; init; } = string.Empty;

    [JsonPropertyName("code")]
    public string Code { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("definition")]
    public string? Definition { get; init; }
}

/// <summary>A role of the per-entity authorization (USEC-001 3).</summary>
public sealed class CatalogRole
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    /// <summary>Status codes the role may set.</summary>
    [JsonPropertyName("statuses")]
    public List<string> Statuses { get; init; } = [];

    [JsonPropertyName("project_actions")]
    public List<string> ProjectActions { get; init; } = [];

    [JsonPropertyName("topic_actions")]
    public List<string> TopicActions { get; init; } = [];

    [JsonPropertyName("comment_actions")]
    public List<string> CommentActions { get; init; } = [];
}

/// <summary>
/// The embedded <c>ontology/mont-bcf-catalog.json</c>: the single source of the bcfMaint guideline
/// and of the project extensions (BR-14), plus the role model of the per-entity authorization.
/// </summary>
public sealed class BcfCatalog
{
    public const string ResourceName = "Gaeco.BcfMaint.Domain.mont-bcf-catalog.json";

    [JsonPropertyName("version")]
    public string Version { get; init; } = string.Empty;

    [JsonPropertyName("classification")]
    public CatalogClassification Classification { get; init; } = new();

    [JsonPropertyName("properties")]
    public List<CatalogProperty> Properties { get; init; } = [];

    [JsonPropertyName("extensions")]
    public CatalogExtensions Extensions { get; init; } = new();

    [JsonPropertyName("roles")]
    public Dictionary<string, JsonElement> RawRoles { get; init; } = [];

    [JsonIgnore]
    public IReadOnlyDictionary<string, CatalogRole> Roles => _roles ??= RawRoles
        .Where(r => r.Value.ValueKind == JsonValueKind.Object)
        .ToDictionary(r => r.Key, r => r.Value.Deserialize<CatalogRole>()!, StringComparer.OrdinalIgnoreCase);

    private Dictionary<string, CatalogRole>? _roles;

    /// <summary>The status a new topic gets when the client sends none.</summary>
    public CatalogItem InitialStatus => Extensions.TopicStatus.Items.First(i => i.Initial);

    public static BcfCatalog Load()
    {
        using var stream = typeof(BcfCatalog).Assembly.GetManifestResourceStream(ResourceName)
                           ?? throw new InvalidOperationException($"Embedded resource {ResourceName} is missing.");
        return Parse(stream);
    }

    public static BcfCatalog Parse(Stream json) =>
        JsonSerializer.Deserialize<BcfCatalog>(json) ?? throw new InvalidOperationException("Empty bcfMaint catalog.");

    public string PropertyIri(string local) =>
        Properties.FirstOrDefault(p => p.Local == local)?.Iri
        ?? throw new InvalidOperationException($"The catalog has no property '{local}'.");
}
