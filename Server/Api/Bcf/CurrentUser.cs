// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.Security.Claims;
using System.Text.Json;
using Gaeco.BcfMaint.Api.Options;
using Microsoft.Extensions.Options;

namespace Gaeco.BcfMaint.Api.Bcf;

/// <summary>The caller as BCF sees it: id (author, assigned_to), display name and bcfMaint role.</summary>
/// <param name="Subject">The Keycloak <c>sub</c>, the <c>Actor</c> of the graph changes the user makes.</param>
public sealed record BcfUser(string Id, string? Name, string Role, string? Subject = null);

public interface ICurrentUser
{
    BcfUser Get();
}

/// <summary>
/// Reads the user from the JWT: id = <c>preferred_username</c> (then email, sub), role from the client
/// roles of <c>app-bcf-maint</c> (<c>resource_access</c>) and groups via <see cref="BcfOptions.RoleClaims"/>,
/// otherwise <see cref="BcfOptions.DefaultRole"/>.
/// Personal data stays here and in Postgres, never in the graph (BR-11).
/// </summary>
public sealed class CurrentUser(IHttpContextAccessor accessor, IOptions<BcfOptions> options, IOptions<KeycloakOptions> keycloak) : ICurrentUser
{
    private static readonly string[] RoleOrder = ["operator", "provider", "reporter"];

    public BcfUser Get()
    {
        var principal = accessor.HttpContext?.User;
        if (principal?.Identity?.IsAuthenticated != true)
            return new BcfUser("anonymous", "Anonymous", options.Value.DefaultRole);

        var id = principal.FindFirstValue("preferred_username")
                 ?? principal.FindFirstValue("email")
                 ?? principal.FindFirstValue(ClaimTypes.NameIdentifier)
                 ?? principal.FindFirstValue("sub")
                 ?? "unknown";
        var name = principal.FindFirstValue("name") ?? id;
        return new BcfUser(id, name, ResolveRole(TokenRoles(principal, keycloak.Value.ClientId)), principal.FindFirstValue("sub"));
    }

    internal string ResolveRole(IReadOnlySet<string> tokenRoles)
    {
        foreach (var role in RoleOrder)
        {
            if (options.Value.RoleClaims.TryGetValue(role, out var claims) && claims.Any(tokenRoles.Contains))
                return role;
        }

        return options.Value.DefaultRole;
    }

    /// <summary>The roles of the client <paramref name="clientId"/>, groups and plain role claims.</summary>
    internal static IReadOnlySet<string> TokenRoles(ClaimsPrincipal principal, string? clientId)
    {
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var claim in principal.Claims)
        {
            switch (claim.Type)
            {
                case "roles" or "role" or ClaimTypes.Role:
                    roles.Add(claim.Value);
                    break;
                case "groups":
                    roles.Add(claim.Value.TrimStart('/'));
                    break;
                case "resource_access" when clientId is not null:
                    try
                    {
                        using var document = JsonDocument.Parse(claim.Value);
                        if (document.RootElement.ValueKind == JsonValueKind.Object
                            && document.RootElement.TryGetProperty(clientId, out var client))
                            AddJsonRoles(client.GetRawText(), roles);
                    }
                    catch (JsonException)
                    {
                    }

                    break;
            }
        }

        return roles;
    }

    private static void AddJsonRoles(string json, HashSet<string> roles)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("roles", out var list)
                && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var role in list.EnumerateArray())
                    if (role.GetString() is { } value)
                        roles.Add(value);
            }
        }
        catch (JsonException)
        {
        }
    }
}
