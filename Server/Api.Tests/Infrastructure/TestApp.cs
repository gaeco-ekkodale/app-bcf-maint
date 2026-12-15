// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Gaeco.BcfMaint.Api.Messaging;
using Gaeco.BcfMaint.Api.Storage;
using Gaeco.BcfMaint.Domain.Graph;
using Gaeco.BcfMaint.Domain.Models;
using Gaeco.BcfMaint.Domain.Repositories;
using Gaeco.BcfMaint.Infrastructure;
using Gaeco.Graph.Contracts;
using Gaeco.Graph.Projection;
using Gaeco.UseCase.Projection;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Http;

namespace Gaeco.BcfMaint.Api.Tests.Infrastructure;

/// <summary>
/// The API in memory: InMemory database, in-memory object storage, a recording Kafka sender, no
/// consumer, <see cref="UseCase"/> as the assigned use case, and a header-based test authentication
/// (<c>X-Test-User</c>, <c>X-Test-Roles</c>).
/// </summary>
public sealed class TestApp : WebApplicationFactory<Program>
{
    public static readonly Guid UseCase = Guid.Parse("413e3104-521f-4326-b138-398d2c77cb0c");
    public static readonly Guid Building = Guid.Parse("11111111-1111-4111-8111-111111111111");
    public static readonly Guid IfcBuilding = Guid.Parse("22222222-2222-4222-8222-222222222222");
    public static readonly Guid Door = Guid.Parse("33333333-3333-4333-8333-333333333333");
    public static readonly Guid Door2 = Guid.Parse("33333333-3333-4333-8333-333333333334");
    public static readonly Guid Window = Guid.Parse("44444444-4444-4444-8444-444444444444");
    public static readonly Guid Space = Guid.Parse("55555555-5555-4555-8555-555555555555");
    public static readonly Guid Wall = Guid.Parse("66666666-6666-4666-8666-666666666666");
    public static readonly Guid Equipment = Guid.Parse("5e0c7a52-8f1d-5b9e-a3c4-1d2e3f405162");
    public static readonly Guid FileNode = Guid.Parse("77777777-7777-4777-8777-777777777777");
    public static readonly Guid IfcProject = Guid.Parse("88888888-8888-4888-8888-888888888888");

    private readonly string _database = $"bcfmaint-{Guid.NewGuid():N}";

    private readonly string? _postgres;

    /// <param name="postgres">A migrated PostgreSQL database instead of the InMemory one, where a test needs real transactions.</param>
    public TestApp(string? postgres = null) => _postgres = postgres;

    public InMemoryStorage Storage { get; } = new();

    public RecordingSender Sender { get; } = new();

    public FakeGraph Graph { get; } = new();

    public TestUseCases UseCases { get; } = new(UseCase);

    public TestUseCaseNames UseCaseNames { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Kafka:Address", "localhost:1");
        builder.UseSetting("Kafka:TokenEndpoint", "http://keycloak.test/realms/gaeco/protocol/openid-connect/token");
        builder.UseSetting("KEYCLOAK_CLIENT_ID", "app-bcf-maint");
        builder.UseSetting("KEYCLOAK_CLIENT_SECRET", "test");
        builder.UseSetting("Kafka:ConsumerEnabled", "false");
        builder.UseSetting("Kafka:OutboxDispatcherEnabled", "false");
        builder.UseSetting("Keycloak:ServerUrl", "http://keycloak.test");
        builder.UseSetting("Keycloak:Authority", "http://keycloak.test/realms/gaeco");
        builder.UseSetting("Database:User", "test");
        builder.UseSetting("Database:Password", "test");
        builder.UseSetting("ObjectStorage:ServiceUrl", "http://s3.test");
        builder.UseSetting("ObjectStorage:AccessKey", "test");
        builder.UseSetting("ObjectStorage:SecretKey", "test");
        builder.UseSetting("Bcf:PublicBaseUrl", "https://bcf.test");
        builder.UseSetting("Bcf:DefaultRole", "reporter");

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<BcfMaintDbContext>>();
            services.RemoveAll<Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsConfiguration<BcfMaintDbContext>>();
            services.RemoveAll<BcfMaintDbContext>();
            services.AddDbContext<BcfMaintDbContext>(o =>
            {
                if (_postgres is null)
                    o.UseInMemoryDatabase(_database);
                else
                    o.UseNpgsql(_postgres);
            });
            services.RemoveAll<IObjectStorage>();
            services.AddSingleton<IObjectStorage>(Storage);
            services.RemoveAll<IProjectionRepository>();
            services.AddSingleton<IProjectionRepository>(Graph);
            services.RemoveAll<IGraphProjectionProgress>();
            services.AddSingleton<IGraphProjectionProgress>(UseCases);
            services.RemoveAll<IUseCaseCatalog>();
            services.AddSingleton<IUseCaseCatalog>(UseCaseNames);
            foreach (var reader in services.Where(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)
                         && d.ImplementationType?.Name is { } name
                         && (name.StartsWith("GraphProjectionConsumer", StringComparison.Ordinal)
                             || name.StartsWith("UseCaseProjectionConsumer", StringComparison.Ordinal))).ToList())
                services.Remove(reader);
            services.RemoveAll<IGraphChangeSender>();
            services.AddSingleton<IGraphChangeSender>(Sender);

            services.AddAuthentication(o =>
                {
                    o.DefaultScheme = TestAuthHandler.Scheme;
                    o.DefaultAuthenticateScheme = TestAuthHandler.Scheme;
                    o.DefaultChallengeScheme = TestAuthHandler.Scheme;
                })
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.Scheme, _ => { });
        });
    }

    /// <summary>A client acting as <paramref name="user"/> with the given bcfMaint role.</summary>
    public HttpClient As(string user = "operator@test", string role = "operator")
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-User", user);
        client.DefaultRequestHeaders.Add("X-Test-Roles", $"bcf-{role}");
        return client;
    }

    /// <summary>Seeds the projection: IBPDI building, IfcBuilding, door, window, space, wall, 223P equipment, file reference.</summary>
    public async Task SeedGraphAsync()
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BcfMaintDbContext>();
        if (Graph.Nodes.Count > 0)
            return;
        const string ifc = "https://identifier.buildingsmart.org/uri/buildingsmart/ifc/4.3/class/";
        const string prop = "https://identifier.buildingsmart.org/uri/buildingsmart/ifc/4.3/prop/";
        void Node(Guid id, string cls, string name, string? globalId = null)
        {
            var properties = new Dictionary<string, string> { [prop + "Name"] = name };
            if (globalId is not null)
                properties[prop + "GlobalId"] = globalId;
            Graph.Nodes.Add(new ProjectedNode
            {
                Id = id, ClassificationIdentifier = cls, Name = name, IfcGlobalId = globalId, Properties = properties,
            });
        }

        Node(Building, "https://ibpdi.org/ontology/2.0/Building", "ekkodale Headquarter");
        Node(IfcBuilding, ifc + "IfcBuilding", "ekkodale Headquarter", "1rqhtpJLX6rRbEvetmxT6x");
        Node(Door, ifc + "IfcDoor", "Tür 1", "2q4nLJ1rb158REUD0Q0Dq7");
        Node(Door2, ifc + "IfcDoor", "Tür 2", "2q4nLJ1rb158REUD0Q0DxU");
        Node(Window, ifc + "IfcWindow", "Fenster 1", "3ZLJN37iz6fg7jhk10WbJ6");
        Node(Space, ifc + "IfcSpace", "Großraum", "1Oye_LMvL4pfGuzsS9D0cU");
        Node(Wall, ifc + "IfcWall", "Wand 1", "3QhtCqLJDAuP8_3chsQQwq");
        Node(Equipment, "http://data.ashrae.org/standard223#Equipment", "AHU-01");
        Node(IfcProject, ifc + "IfcProject", "2018_01", "1rqhtpJLX6rRbEvetmxT6w");
        Node(FileNode, "https://gaeco.ekkodale.com/ontology/mont#IfcFileResource", "Buero_Friedrichstrasse_gaeco_2.ifc");
        Graph.Edges.Add(new ProjectedEdge { SubjectId = FileNode, PropertyUri = "https://gaeco.ekkodale.com/ontology/mont#isAbout", ObjectId = IfcProject });
        db.IfcFiles.Add(new IfcFile
        {
            Id = Guid.NewGuid(), UseCaseId = UseCase.ToString(), BuildingNodeId = Building, Name = "Buero_Friedrichstrasse_gaeco_2.ifc",
            Trade = "Architektur", Bucket = "ifc", ObjectKey = "hq.ifc", FileNodeId = FileNode, UpdatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
    }

    /// <summary>Seeds the graph and returns the project id of the HQ building.</summary>
    public async Task<string> ProjectAsync()
    {
        await SeedGraphAsync();
        var projects = await As().GetFromJsonAsync<List<JsonElement>>("/bcf/3.0/projects");
        return projects!.Single(p => p.GetProperty("name").GetString()!.StartsWith("ekkodale Headquarter (", StringComparison.Ordinal))
            .GetProperty("project_id").GetString()!;
    }

    public async Task<List<OutboxMessage>> OutboxAsync(Guid? topic = null)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BcfMaintDbContext>();
        return await db.Outbox.AsNoTracking().Where(o => topic == null || o.TopicGuid == topic).OrderBy(o => o.Id).ToListAsync();
    }

    public async Task<T> WithDbAsync<T>(Func<BcfMaintDbContext, Task<T>> action)
    {
        using var scope = Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<BcfMaintDbContext>());
    }

    public OutboxDispatcher Dispatcher => Services.GetRequiredService<OutboxDispatcher>();
}

public sealed class TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string Scheme = "Test";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Test-User", out var user))
            return Task.FromResult(AuthenticateResult.NoResult());

        var claims = new List<Claim> { new("preferred_username", user!), new("name", user!) };
        if (Request.Headers.TryGetValue("X-Test-Roles", out var roles))
            claims.AddRange(roles.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries).Select(r => new Claim("roles", r.Trim())));
        var identity = new ClaimsIdentity(claims, Scheme);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme)));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = 401;
        Response.ContentType = "application/json";
        await Response.WriteAsync("{\"message\":\"Authentication required.\"}");
    }
}

public sealed class InMemoryStorage : IObjectStorage
{
    public ConcurrentDictionary<string, (byte[] Data, string ContentType)> Objects { get; } = new();

    public string Bucket => "bcfmaint";

    public async Task<StoredObject> PutAsync(string objectKey, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        using var memory = new MemoryStream();
        await content.CopyToAsync(memory, cancellationToken);
        Objects[objectKey] = (memory.ToArray(), contentType);
        return new StoredObject(Bucket, objectKey, memory.Length, contentType);
    }

    public Task<(Stream Content, string ContentType)?> GetAsync(string objectKey, CancellationToken cancellationToken = default) =>
        Task.FromResult<(Stream, string)?>(Objects.TryGetValue(objectKey, out var o) ? (new MemoryStream(o.Data), o.ContentType) : null);

    public Task<PresignedUrl> PresignGetAsync(string objectKey, string? downloadName = null) =>
        Task.FromResult(new PresignedUrl($"https://s3.test/{Bucket}/{objectKey}?signed", DateTimeOffset.UtcNow.AddMinutes(15)));

    public Task EnsureBucketAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>Records the batches the outbox sends; can be told to fail (Kafka outage, T9).</summary>
public sealed class RecordingSender : IGraphChangeSender
{
    public ConcurrentQueue<(IReadOnlyList<InboxEvent> Events, BatchCompleted Completed)> Batches { get; } = new();

    public IEnumerable<InboxEvent> Sent => Batches.SelectMany(b => b.Events);

    public int FailNext { get; set; }

    public Task SendAsync(IReadOnlyList<InboxEvent> events, BatchCompleted completed, CancellationToken cancellationToken)
    {
        if (FailNext > 0)
        {
            FailNext--;
            throw new InvalidOperationException("Broker unavailable (test).");
        }

        Batches.Enqueue((events, completed));
        return Task.CompletedTask;
    }
}

/// <summary>The assigned use cases as the graph projection reports them: listed, each caught up.</summary>
public sealed class TestUseCases : IGraphProjectionProgress
{
    public TestUseCases(params Guid[] useCases) => Assign(useCases);

    public GraphProjectionProgress Current { get; private set; } = new();

    public event EventHandler? Changed;

    /// <summary>Exactly these use cases are assigned from now on.</summary>
    public void Assign(params Guid[] useCases)
    {
        Current = new GraphProjectionProgress
        {
            Listed = true,
            Topics = useCases.ToDictionary(u => GraphTopics.Current(u), _ => new GraphTopicProgress { CaughtUp = true }),
        };
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The reader starts over: no use case known.</summary>
    public void Unlist()
    {
        Current = new GraphProjectionProgress();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>The names of the use cases, instead of the table of Gaeco.UseCase.Projection: none until named.</summary>
public sealed class TestUseCaseNames : IUseCaseCatalog
{
    private readonly ConcurrentDictionary<Guid, string> _names = new();

    public void Name(Guid useCase, string name) => _names[useCase] = name;

    private List<UseCaseInfo> Where(Func<Guid, bool> include) =>
        [.. _names.Where(n => include(n.Key)).Select(n => new UseCaseInfo(n.Key, n.Value, null))
            .OrderBy(u => u.Name, StringComparer.Ordinal).ThenBy(u => u.UseCaseId)];

    public Task<IReadOnlyList<UseCaseInfo>> GetUseCasesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<UseCaseInfo>>(Where(_ => true));

    public Task<IReadOnlyList<UseCaseInfo>> GetUseCasesAsync(IEnumerable<Guid> useCaseIds, CancellationToken cancellationToken = default)
    {
        var ids = useCaseIds.ToHashSet();
        return Task.FromResult<IReadOnlyList<UseCaseInfo>>(Where(ids.Contains));
    }

    public Task<UseCaseInfo?> FindUseCaseAsync(Guid useCaseId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Where(id => id == useCaseId).FirstOrDefault());
}

/// <summary>The graphs of the use cases in memory, instead of the tables of Gaeco.Graph.Projection.</summary>
public sealed class FakeGraph : IProjectionRepository
{
    private readonly ConcurrentDictionary<Guid, UseCaseGraph> _graphs = new();

    /// <summary>The graph of <see cref="TestApp.UseCase"/>.</summary>
    public ConcurrentBag<ProjectedNode> Nodes => Of(TestApp.UseCase).Nodes;

    public ConcurrentBag<ProjectedEdge> Edges => Of(TestApp.UseCase).Edges;

    public UseCaseGraph Of(Guid useCase) => _graphs.GetOrAdd(useCase, _ => new UseCaseGraph());

    public Task<ProjectedNode?> GetNodeAsync(Guid useCase, Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(Of(useCase).Nodes.FirstOrDefault(n => n.Id == id));

    public Task<IReadOnlyList<ProjectedNode>> GetNodesAsync(Guid useCase, IEnumerable<Guid> ids, CancellationToken cancellationToken = default)
    {
        var set = ids.ToHashSet();
        return Task.FromResult<IReadOnlyList<ProjectedNode>>([.. Of(useCase).Nodes.Where(n => set.Contains(n.Id))]);
    }

    public Task<IReadOnlyList<ProjectedNode>> GetNodesByClassificationAsync(Guid useCase, IEnumerable<string> classifications,
        CancellationToken cancellationToken = default)
    {
        var set = classifications.ToHashSet();
        return Task.FromResult<IReadOnlyList<ProjectedNode>>([.. Of(useCase).Nodes.Where(n => set.Contains(n.ClassificationIdentifier))]);
    }

    public Task<IReadOnlyList<ProjectedEdge>> GetEdgesAsync(Guid useCase, string? propertyUri, Guid? subjectId = null, Guid? objectId = null,
        string? subjectClassification = null, CancellationToken cancellationToken = default)
    {
        var (Nodes, Edges) = (Of(useCase).Nodes, Of(useCase).Edges);
        return Task.FromResult<IReadOnlyList<ProjectedEdge>>([.. Edges.Where(e =>
            (propertyUri is null || e.PropertyUri == propertyUri)
            && (subjectId is null || e.SubjectId == subjectId)
            && (objectId is null || e.ObjectId == objectId)
            && (subjectClassification is null || Nodes.Any(n => n.Id == e.SubjectId && n.ClassificationIdentifier == subjectClassification)))]);
    }

    public Task<GraphSnapshot> LoadSubgraphAsync(Guid useCase, Guid rootId, IReadOnlyCollection<string> downwardRelations, string incomingPropertyUri,
        int maxDepth, CancellationToken cancellationToken = default)
    {
        var (Nodes, Edges) = (Of(useCase).Nodes, Of(useCase).Edges);
        var reached = new HashSet<Guid> { rootId };
        var edges = new List<ProjectedEdge>();
        var frontier = new List<Guid> { rootId };
        for (var depth = 0; depth < maxDepth && frontier.Count > 0; depth++)
        {
            var next = Edges.Where(e => frontier.Contains(e.SubjectId) && downwardRelations.Contains(e.PropertyUri)).ToList();
            edges.AddRange(next);
            frontier = [.. next.Select(e => e.ObjectId).Where(reached.Add)];
        }

        var incoming = Edges.Where(e => e.PropertyUri == incomingPropertyUri && reached.Contains(e.ObjectId)).ToList();
        edges.AddRange(incoming);
        var ids = reached.Concat(incoming.Select(e => e.SubjectId)).ToHashSet();
        return Task.FromResult(new GraphSnapshot(Nodes.Where(n => ids.Contains(n.Id)), edges));
    }

    public Task<(int Nodes, int Edges)> CountAsync(Guid useCase, CancellationToken cancellationToken = default) =>
        Task.FromResult((Of(useCase).Nodes.Count, Of(useCase).Edges.Count));

    public Task<IReadOnlyList<ProjectedNode>> FindByIfcGlobalIdAsync(Guid useCase, string globalId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ProjectedNode>>([.. Of(useCase).Nodes.Where(n => n.IfcGlobalId == globalId)]);

    public Task<IReadOnlyList<ProjectedNode>> AncestorsAsync(Guid useCase, Guid id, IReadOnlyCollection<string> relations, int maxDepth,
        CancellationToken cancellationToken = default)
    {
        var (Nodes, Edges) = (Of(useCase).Nodes, Of(useCase).Edges);
        var reached = new HashSet<Guid> { id };
        var frontier = new List<Guid> { id };
        var order = new List<Guid>();
        for (var depth = 0; depth < maxDepth && frontier.Count > 0; depth++)
        {
            frontier = [.. Edges.Where(e => frontier.Contains(e.ObjectId) && relations.Contains(e.PropertyUri)).Select(e => e.SubjectId).Where(reached.Add)];
            order.AddRange(frontier);
        }

        return Task.FromResult<IReadOnlyList<ProjectedNode>>([.. order.Select(o => Nodes.FirstOrDefault(n => n.Id == o)).OfType<ProjectedNode>()]);
    }
}

public sealed class UseCaseGraph
{
    public ConcurrentBag<ProjectedNode> Nodes { get; } = [];

    public ConcurrentBag<ProjectedEdge> Edges { get; } = [];
}

public static class HttpExtensions
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<JsonElement> JsonAsync(this HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return string.IsNullOrWhiteSpace(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    public static Task<HttpResponseMessage> PostJsonAsync(this HttpClient client, string url, object body) =>
        client.PostAsJsonAsync(url, body, Json);

    public static Task<HttpResponseMessage> PutJsonAsync(this HttpClient client, string url, object body) =>
        client.PutAsJsonAsync(url, body, Json);

    public static MultipartFormDataContent File(string name, byte[] data, string contentType)
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(data);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        content.Add(file, "file", name);
        return content;
    }
}
