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
using Gaeco.BcfMaint.Api.Options;
using Microsoft.Extensions.Options;

namespace Gaeco.BcfMaint.Api.Services;

/// <summary>
/// Absolute URLs of this server as clients see them: <see cref="BcfOptions.PublicBaseUrl"/>, otherwise
/// scheme and host of the request (forwarded headers are honoured, Program.cs).
/// </summary>
public sealed class PublicUrls(IOptions<BcfOptions> options, IHttpContextAccessor accessor)
{
    public string BaseUrl
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(options.Value.PublicBaseUrl))
                return options.Value.PublicBaseUrl.TrimEnd('/');
            var request = accessor.HttpContext?.Request;
            return request is null ? "http://localhost" : $"{request.Scheme}://{request.Host}{request.PathBase}".TrimEnd('/');
        }
    }

    public string BcfApiBaseUrl => $"{BaseUrl}/bcf/3.0";

    public string FoundationApiBaseUrl => $"{BaseUrl}/foundation/1.1";
}

/// <summary>JSON of the BCF API: snake_case names come from the generated models, enums as their spec values.</summary>
public static class BcfJson
{
    public static readonly JsonSerializerOptions Options = Configure(new JsonSerializerOptions(JsonSerializerDefaults.Web));

    public static JsonSerializerOptions Configure(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter());
        // Optional properties are omitted, not null: several schemas do not allow null (spec/README.md).
        options.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        return options;
    }
}
