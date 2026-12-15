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
using Gaeco.BcfMaint.Api.Options;
using Gaeco.BcfMaint.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Gaeco.BcfMaint.Api.Extensions;

public static class ServiceExtensions
{
    /// <summary>
    /// JWT bearer against Keycloak (stack authentication, Foundation OAuth2). Metadata/JWKS are fetched from
    /// <see cref="KeycloakOptions.ServerUrl"/>, the issuer is checked against <see cref="KeycloakOptions.Authority"/>,
    /// and the token must name the service's client <see cref="KeycloakOptions.ClientId"/> in <c>aud</c>. 401/403 answer in the Foundation error format (E1).
    /// With <paramref name="requireAuthentication"/> false every [Authorize] passes (tests, local experiments).
    /// </summary>
    public static IServiceCollection AddKeycloakAuthentication(this IServiceCollection services, IHostEnvironment environment,
        bool requireAuthentication = true)
    {
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<KeycloakOptions>>((bearer, keycloak) =>
            {
                var options = keycloak.Value;
                bearer.RequireHttpsMetadata = environment.IsProduction() && options.RealmUrl.StartsWith("https", StringComparison.OrdinalIgnoreCase);
                bearer.IncludeErrorDetails = true;
                bearer.MetadataAddress = $"{options.RealmUrl}/.well-known/openid-configuration";
                bearer.MapInboundClaims = false;
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateAudience = true,
                    ValidAudience = options.ClientId,
                    ValidateIssuer = true,
                    ValidIssuers = [.. options.ValidIssuers()],
                    ValidateIssuerSigningKey = true,
                    ValidateLifetime = true,
                    NameClaimType = "preferred_username",
                };
                bearer.Events = new JwtBearerEvents
                {
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();
                        await WriteError(context.Response, StatusCodes.Status401Unauthorized,
                            context.ErrorDescription ?? "Authentication required: send a bearer token (GET /foundation/1.1/auth).");
                    },
                    OnForbidden = context => WriteError(context.Response, StatusCodes.Status403Forbidden, "Forbidden."),
                };
            });

        services.AddAuthorization(options =>
        {
            // Production always requires a token, whatever the configuration says.
            if (!requireAuthentication && !environment.IsProduction())
            {
                var open = new AuthorizationPolicyBuilder().RequireAssertion(_ => true).Build();
                options.DefaultPolicy = open;
                options.FallbackPolicy = null;
            }
        });
        return services;
    }

    public static IServiceCollection AddPostgres(this IServiceCollection services) =>
        services.AddDbContext<BcfMaintDbContext>((provider, builder) =>
            builder.UseNpgsql(provider.GetRequiredService<IOptions<PostgresOptions>>().Value.ConnectionString));

    private static Task WriteError(HttpResponse response, int status, string message)
    {
        response.StatusCode = status;
        response.ContentType = "application/json";
        return response.WriteAsync(JsonSerializer.Serialize(new FoundationError(message), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }
}
