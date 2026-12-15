// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.BcfMaint.Api.Bcf.Generated.Foundation;
using Gaeco.BcfMaint.Api.Options;
using Gaeco.BcfMaint.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.Extensions.Options;
using FoundationVersion = Gaeco.BcfMaint.Api.Bcf.Generated.Foundation.Version;

namespace Gaeco.BcfMaint.Api.Bcf.Controllers;

/// <summary>
/// OpenCDE Foundation API 1.1 (PBI 9985): versions, authentication discovery against the stack's
/// Keycloak (authorization code grant with the public client <see cref="KeycloakOptions.BcfClientId"/>),
/// current user. Dynamic client registration is not offered (<c>oauth2_dynamic_client_reg_url</c> null).
/// </summary>
[ServiceFilter(typeof(BcfErrorFilter))]
public sealed class FoundationController(
    ICurrentUser currentUser,
    PublicUrls urls,
    IOptions<KeycloakOptions> keycloak) : FoundationControllerBase
{
    public static readonly string[] SupportedVersions = ["1.0", "1.1"];

    [AllowAnonymous]
    public override Task<ActionResult<VersionsResponse>> GetVersions() =>
        Task.FromResult<ActionResult<VersionsResponse>>(new VersionsResponse
        {
            Versions =
            [
                new FoundationVersion
                {
                    Api_id = VersionApi_id.Foundation,
                    Version_id = "1.1",
                    Detailed_version = "https://github.com/buildingSMART/foundation-API/tree/v1.1",
                    Api_base_url = new Uri(urls.FoundationApiBaseUrl),
                },
                new FoundationVersion
                {
                    Api_id = VersionApi_id.Bcf,
                    Version_id = "3.0",
                    Detailed_version = "https://github.com/buildingSMART/BCF-API/tree/release_3_0",
                    Api_base_url = new Uri(urls.BcfApiBaseUrl),
                },
            ],
        });

    [AllowAnonymous]
    public override Task<ActionResult<AuthenticationInfoResponse>> GetAuthenticationInfo()
    {
        CheckVersion();
        var realm = keycloak.Value.PublicRealmUrl;
        return Task.FromResult<ActionResult<AuthenticationInfoResponse>>(new AuthenticationInfoResponse
        {
            Oauth2_auth_url = $"{realm}/protocol/openid-connect/auth",
            Oauth2_token_url = new Uri($"{realm}/protocol/openid-connect/token"),
            Oauth2_dynamic_client_reg_url = null,
            Http_basic_supported = false,
            Supported_oauth2_flows = [Supported_oauth2_flows.Authorization_code_grant],
        });
    }

    [Authorize]
    public override Task<ActionResult<UserResponse>> GetCurrentUser()
    {
        CheckVersion();
        var user = currentUser.Get();
        return Task.FromResult<ActionResult<UserResponse>>(new UserResponse { Id = user.Id, Name = user.Name });
    }

    /// <summary>Removed from routing by <see cref="RemoveDynamicClientRegistration"/>.</summary>
    public override Task<ActionResult<DynamicClientRegistrationResponse>> RegisterClient(Uri registerClientPath, DynamicClientRegistrationRequest body = null!) =>
        throw new BcfException(StatusCodes.Status501NotImplemented, "Dynamic client registration is not supported.");

    private void CheckVersion()
    {
        var version = RouteData.Values["foundation_version"] as string;
        if (!SupportedVersions.Contains(version))
            throw new BcfException(StatusCodes.Status404NotFound, $"Foundation version '{version}' is not supported; see GET /foundation/versions.");
    }
}

/// <summary>
/// The generated Foundation base maps dynamic client registration to <c>POST /{registerClientPath}</c>,
/// which would catch every POST at the root. The action is removed; auth discovery says it is not offered.
/// </summary>
public sealed class RemoveDynamicClientRegistration : IApplicationModelConvention
{
    public void Apply(ApplicationModel application)
    {
        foreach (var controller in application.Controllers.Where(c => c.ControllerType == typeof(FoundationController)))
        {
            foreach (var action in controller.Actions.Where(a => a.ActionName == nameof(FoundationController.RegisterClient)).ToList())
                controller.Actions.Remove(action);
        }
    }
}
