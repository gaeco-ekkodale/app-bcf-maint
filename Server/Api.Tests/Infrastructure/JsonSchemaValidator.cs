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

namespace Gaeco.BcfMaint.Api.Tests.Infrastructure;

/// <summary>
/// Validates JSON against the schemas of buildingSMART BCF-API (release_3_0) and foundation-API, which
/// are draft-3 style: <c>"required": true</c> on properties, <c>type</c> as string or array (incl. null),
/// <c>items</c>, <c>enum</c>, <c>minItems</c> and relative file <c>$ref</c>s. Enough for those files, nothing more.
/// </summary>
public sealed class JsonSchemaValidator(string root)
{
    private readonly Dictionary<string, JsonElement> _cache = new(StringComparer.OrdinalIgnoreCase);

    public static string SpecDirectory => Path.Combine(AppContext.BaseDirectory, "Spec");

    public IReadOnlyList<string> Validate(JsonElement value, string schemaFile)
    {
        var errors = new List<string>();
        var path = Path.GetFullPath(Path.Combine(root, schemaFile));
        Check(value, Load(path), Path.GetDirectoryName(path)!, "$", errors);
        return errors;
    }

    private JsonElement Load(string path)
    {
        if (!_cache.TryGetValue(path, out var schema))
        {
            schema = JsonDocument.Parse(File.ReadAllText(path)).RootElement.Clone();
            _cache[path] = schema;
        }

        return schema;
    }

    private void Check(JsonElement value, JsonElement schema, string directory, string at, List<string> errors)
    {
        if (schema.TryGetProperty("$ref", out var reference))
        {
            var path = Path.GetFullPath(Path.Combine(directory, reference.GetString()!));
            Check(value, Load(path), Path.GetDirectoryName(path)!, at, errors);
            return;
        }

        if (schema.TryGetProperty("type", out var type) && !TypeMatches(value, type))
        {
            errors.Add($"{at}: expected {type.GetRawText()}, got {value.ValueKind}");
            return;
        }

        if (schema.TryGetProperty("enum", out var allowed) && value.ValueKind == JsonValueKind.String
            && !allowed.EnumerateArray().Any(a => a.ValueKind == JsonValueKind.String && a.GetString() == value.GetString()))
            errors.Add($"{at}: '{value.GetString()}' not in enum {allowed.GetRawText()}");

        if (value.ValueKind == JsonValueKind.Object && schema.TryGetProperty("properties", out var properties))
        {
            foreach (var property in properties.EnumerateObject())
            {
                var present = value.TryGetProperty(property.Name, out var child);
                var required = property.Value.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.True;
                if (!present)
                {
                    if (required)
                        errors.Add($"{at}.{property.Name}: required property missing");
                    continue;
                }

                if (required && child.ValueKind == JsonValueKind.Null && !AllowsNull(property.Value))
                    errors.Add($"{at}.{property.Name}: required property is null");
                if (child.ValueKind != JsonValueKind.Null || !AllowsNull(property.Value))
                    Check(child, property.Value, directory, $"{at}.{property.Name}", errors);
            }

            if (schema.TryGetProperty("required", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var name in list.EnumerateArray().Select(n => n.GetString()!).Where(n => !value.TryGetProperty(n, out _)))
                    errors.Add($"{at}.{name}: required property missing");
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            if (schema.TryGetProperty("minItems", out var min) && value.GetArrayLength() < min.GetInt32())
                errors.Add($"{at}: fewer than {min.GetInt32()} items");
            if (schema.TryGetProperty("items", out var items))
            {
                var i = 0;
                foreach (var item in value.EnumerateArray())
                    Check(item, items, directory, $"{at}[{i++}]", errors);
            }
        }
    }

    private static bool AllowsNull(JsonElement schema) =>
        schema.TryGetProperty("type", out var type)
        && (type.ValueKind == JsonValueKind.Array
            ? type.EnumerateArray().Any(t => t.GetString() == "null")
            : type.GetString() == "null");

    private static bool TypeMatches(JsonElement value, JsonElement type) =>
        type.ValueKind == JsonValueKind.Array
            ? type.EnumerateArray().Any(t => TypeMatches(value, t.GetString()!))
            : TypeMatches(value, type.GetString()!);

    private static bool TypeMatches(JsonElement value, string type) => type switch
    {
        "string" => value.ValueKind == JsonValueKind.String,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
        "number" => value.ValueKind == JsonValueKind.Number,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "array" => value.ValueKind == JsonValueKind.Array,
        "object" => value.ValueKind == JsonValueKind.Object,
        "null" => value.ValueKind == JsonValueKind.Null,
        "any" => true,
        _ => false,
    };
}
