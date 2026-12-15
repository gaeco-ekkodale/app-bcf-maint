// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.ComponentModel.DataAnnotations;
using Confluent.Kafka;

namespace Gaeco.BcfMaint.Api.Options;

/// <summary>
/// The broker and the login of the service, shared by the inbox writer, the graph projection and the
/// IFC file reader. Topics, consumer groups and client tuning are fixed in code.
/// </summary>
public class KafkaOptions
{
    public const string SectionName = "Kafka";

    /// <summary>The variable with the service's Keycloak client id, set by the AppOrchestrator.</summary>
    public const string ClientIdVariable = "KEYCLOAK_CLIENT_ID";

    /// <summary>The variable with the client's secret, set by the AppOrchestrator.</summary>
    public const string ClientSecretVariable = "KEYCLOAK_CLIENT_SECRET";

    /// <summary>The broker's largest message, for the IFC file reader.</summary>
    public const int MessageMaxBytes = 52428800;

    /// <summary>Bootstrap servers (<c>KAFKA_ADDRESS</c>; locally <c>gaeco-broker:29092</c> in Docker, <c>localhost:9092</c> from the host).</summary>
    [Required]
    public string Address { get; set; } = string.Empty;

    /// <summary>The Keycloak token endpoint: <c>&lt;keycloak&gt;/realms/&lt;realm&gt;/protocol/openid-connect/token</c>.</summary>
    [Required]
    public string? TokenEndpoint { get; set; }

    /// <summary>The service's Keycloak client <c>app-bcf-maint</c>, from <see cref="ClientIdVariable"/>.</summary>
    [Required(ErrorMessage = ClientIdVariable + " is missing: the service's Keycloak client, set by the AppOrchestrator.")]
    public string? ClientId { get; set; }

    /// <summary>The secret of <see cref="ClientId"/>, from <see cref="ClientSecretVariable"/>.</summary>
    [Required(ErrorMessage = ClientSecretVariable + " is missing: the secret of the service's Keycloak client, set by the AppOrchestrator.")]
    public string? ClientSecret { get; set; }

    /// <summary>False runs the API without reading Kafka (tests).</summary>
    public bool ConsumerEnabled { get; set; } = true;

    /// <summary>False keeps graph changes in the outbox (tests).</summary>
    public bool OutboxDispatcherEnabled { get; set; } = true;

    /// <summary>Takes the client from <see cref="ClientIdVariable"/> and <see cref="ClientSecretVariable"/>.</summary>
    public KafkaOptions WithClient(IConfiguration configuration)
    {
        ClientId = configuration[ClientIdVariable];
        ClientSecret = configuration[ClientSecretVariable];
        return this;
    }

    /// <summary>The module in the graph topics and message keys: the full client id.</summary>
    public string Module => ClientId ?? string.Empty;

    /// <summary>A consumer group of the service: the client id, a dot and the name.</summary>
    public string ConsumerGroup(string name) => $"{ClientId}.{name}";

    /// <summary>A transactional id of the service: the client id, a dot and the purpose.</summary>
    public string TransactionalId(string purpose) => $"{ClientId}.{purpose}";

    /// <summary>
    /// Adds the login to the broker: an access token of the client's service account with the scope
    /// <c>kafka</c> (SASL/OAUTHBEARER).
    /// </summary>
    public void ApplyLogin(ClientConfig config)
    {
        config.SecurityProtocol = SecurityProtocol.SaslPlaintext;
        config.SaslMechanism = SaslMechanism.OAuthBearer;
        config.SaslOauthbearerMethod = SaslOauthbearerMethod.Oidc;
        config.SaslOauthbearerTokenEndpointUrl = TokenEndpoint;
        config.SaslOauthbearerClientId = ClientId;
        config.SaslOauthbearerClientSecret = ClientSecret;
        config.SaslOauthbearerScope = "kafka";
    }
}

/// <summary>
/// Keycloak / Entra via Keycloak. Issuer and metadata URL are kept apart (local-e2e FINDINGS F1): inside
/// docker the metadata/JWKS come from <c>http://keycloak-server:8080/realms/gaeco</c> while tokens carry
/// the browser-facing issuer <c>http://localhost:9345/realms/gaeco</c>.
/// </summary>
public class KeycloakOptions
{
    public const string SectionName = "Keycloak";

    /// <summary>Base URL used to fetch metadata and signing keys, e.g. <c>http://keycloak-server:8080</c>.</summary>
    [Required]
    public string ServerUrl { get; set; } = string.Empty;

    [Required]
    public string Realm { get; set; } = "gaeco";

    /// <summary>The expected token issuer and the browser-facing realm URL. Empty: <see cref="RealmUrl"/>.</summary>
    public string? Authority { get; set; }

    /// <summary>Additional accepted issuers (comma separated).</summary>
    public string? AdditionalIssuers { get; set; }

    /// <summary>False only for tests and local experiments: every endpoint becomes anonymous. Ignored in Production.</summary>
    public bool RequireAuthentication { get; set; } = true;

    /// <summary>
    /// The service's client <c>app-bcf-maint</c> (<c>KEYCLOAK_CLIENT_ID</c>): a token must name it in
    /// <c>aud</c>, and its roles decide the bcfMaint role.
    /// </summary>
    [Required(ErrorMessage = "KEYCLOAK_CLIENT_ID is missing: the service's Keycloak client, set by the AppOrchestrator.")]
    public string? ClientId { get; set; }

    /// <summary>
    /// The public client external BCF clients use for the authorization code flow (Foundation auth
    /// discovery). Keycloak has no dynamic client registration for public clients here.
    /// </summary>
    public string BcfClientId { get; set; } = "app-bcf-maint-bcf-client";

    public string RealmUrl => $"{ServerUrl.TrimEnd('/')}/realms/{Realm}";

    /// <summary>The realm URL as browsers and BCF clients see it.</summary>
    public string PublicRealmUrl => string.IsNullOrWhiteSpace(Authority) ? RealmUrl : Authority.TrimEnd('/');

    public IEnumerable<string> ValidIssuers()
    {
        if (!string.IsNullOrWhiteSpace(Authority))
            yield return Authority.TrimEnd('/');
        yield return RealmUrl;
        foreach (var issuer in (AdditionalIssuers ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            yield return issuer.TrimEnd('/');
    }
}

public class PostgresOptions
{
    public const string SectionName = "Database";

    public string Host { get; set; } = "localhost";

    [Range(1, 65535)]
    public int Port { get; set; } = 5432;

    [Required]
    public string Name { get; set; } = "bcfmaint";

    [Required]
    public string User { get; set; } = string.Empty;

    [Required]
    public string Password { get; set; } = string.Empty;

    public string ConnectionString =>
        $"Host={Host};Port={Port};Database={Name};Username={User};Password={Password}";
}

/// <summary>
/// gaeco-s3 (SeaweedFS). Uploads go through <see cref="ServiceUrl"/> (reachable from the container);
/// presigned download URLs are signed against <see cref="PublicUrl"/>, because the host is part of the
/// s3v4 signature (IFClite, SPIKE-S3).
/// </summary>
public class ObjectStorageOptions
{
    public const string SectionName = "ObjectStorage";

    [Required]
    public string ServiceUrl { get; set; } = string.Empty;

    /// <summary>Browser-facing endpoint. Empty: <see cref="ServiceUrl"/>.</summary>
    public string? PublicUrl { get; set; }

    [Required]
    public string AccessKey { get; set; } = string.Empty;

    [Required]
    public string SecretKey { get; set; } = string.Empty;

    [Required]
    public string Region { get; set; } = "us-east-1";

    /// <summary>The bucket of bcfMaint (snapshots, bitmaps, documents, BIM snippets); created on start if missing.</summary>
    [Required]
    public string Bucket { get; set; } = "bcfmaint";

    [Range(10, 86400)]
    public int UrlTtlSeconds { get; set; } = 900;

    /// <summary>Upper limit of one upload (documents, snapshots, BIM snippets).</summary>
    [Range(1024, long.MaxValue)]
    public long MaxUploadBytes { get; set; } = 104857600;

    public string EffectivePublicUrl => string.IsNullOrWhiteSpace(PublicUrl) ? ServiceUrl : PublicUrl;
}

/// <summary>The BCF server itself.</summary>
public class BcfOptions
{
    public const string SectionName = "Bcf";

    /// <summary>
    /// Absolute public base URL of this server (no trailing slash), e.g. <c>https://bcf.example.com</c>.
    /// Used for <c>api_base_url</c> in the versions service and on the link node. Empty: taken from the request.
    /// </summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>The role a user gets when none of <see cref="RoleClaims"/> matches (operator | provider | reporter).</summary>
    [Required]
    public string DefaultRole { get; set; } = "reporter";

    /// <summary>
    /// Client roles of <c>app-bcf-maint</c> or groups per bcfMaint role, e.g. <c>Bcf__RoleClaims__operator__0=bcf-operator</c>.
    /// Checked in the order operator, provider, reporter; the first match wins.
    /// </summary>
    public Dictionary<string, List<string>> RoleClaims { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["operator"] = ["bcf-operator"],
        ["provider"] = ["bcf-provider"],
        ["reporter"] = ["bcf-reporter"],
    };

    /// <summary>Users offered as assigned_to in the extensions, besides everyone who already wrote in a project.</summary>
    public List<string> Users { get; set; } = [];

    /// <summary>Prefix of server_assigned_id; the project name's initials are appended (e.g. BCF-HQ-00012).</summary>
    [Required]
    public string IdPrefix { get; set; } = "BCF";

    /// <summary>Upper limit of $top for collections.</summary>
    [Range(1, 100000)]
    public int MaxPageSize { get; set; } = 1000;
}
