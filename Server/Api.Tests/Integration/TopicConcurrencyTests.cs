// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.Net;
using System.Security.Claims;
using Gaeco.BcfMaint.Api.Bcf;
using Gaeco.BcfMaint.Api.Services;
using Gaeco.BcfMaint.Api.Tests.Infrastructure;
using Gaeco.BcfMaint.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace Gaeco.BcfMaint.Api.Tests.Integration;

/// <summary>
/// Two status changes of one topic at the same time (optimistic concurrency on <c>bcf_topic.version</c>): the one
/// based on an outdated read fails with 409 and leaves nothing behind. PostgreSQL in Docker (Testcontainers), with
/// the migrations of the service: only a real transaction takes the graph changes of the failed request back.
/// </summary>
[Trait("Category", "Integration")]
public sealed class TopicConcurrencyTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18").Build();
    private TestApp _app = null!;
    private string _project = string.Empty;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        var options = new DbContextOptionsBuilder<BcfMaintDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options;
        await using (var db = new BcfMaintDbContext(options))
            await db.Database.MigrateAsync();

        _app = new TestApp(_postgres.GetConnectionString());
        _project = await _app.ProjectAsync();
    }

    public async Task DisposeAsync()
    {
        _app.Dispose();
        await _postgres.DisposeAsync();
    }

    [Fact]
    public async Task A_status_change_based_on_an_outdated_read_fails_with_409_and_writes_no_graph_change()
    {
        var report = await _app.As("melder@test", "reporter").PostJsonAsync($"/api/projects/{_project}/reports",
            new { title = "Tür schließt nicht", ifc_guid = "2q4nLJ1rb158REUD0Q0Dq7" });
        report.StatusCode.ShouldBe(HttpStatusCode.Created, await report.Content.ReadAsStringAsync());
        var topic = Guid.Parse((await report.JsonAsync()).GetProperty("guid").GetString()!);
        var groups = (await _app.OutboxAsync(topic)).Select(m => m.Group).Distinct().Count();

        // Request A reads the open topic ...
        using var scope = _app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<BcfMaintDbContext>().Topics.FirstAsync(t => t.Guid == topic);

        // ... request B rejects it meanwhile ...
        var rejected = await _app.As().PostJsonAsync($"/api/projects/{_project}/topics/{topic}/status", new { topic_status = "Abgelehnt" });
        rejected.StatusCode.ShouldBe(HttpStatusCode.OK, await rejected.Content.ReadAsStringAsync());

        // ... and A accepts the open topic it read: both pass the status rules, only one may be saved.
        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("preferred_username", "betreiber2@test"), new Claim("roles", "bcf-operator")], "Test")),
        };
        var conflict = await Should.ThrowAsync<BcfException>(() => scope.ServiceProvider.GetRequiredService<TopicService>()
            .SetStatusAsync(_project, topic.ToString(), "Angenommen", null, CancellationToken.None));

        conflict.StatusCode.ShouldBe(StatusCodes.Status409Conflict);
        (await (await _app.As().GetAsync($"/bcf/3.0/projects/{_project}/topics/{topic}")).JsonAsync())
            .GetProperty("topic_status").GetString().ShouldBe("Abgelehnt");
        var outbox = await _app.OutboxAsync(topic);
        outbox.Select(m => m.Group).Distinct().Count().ShouldBe(groups);
        outbox.ShouldNotContain(m => m.Payload.Contains("IfcTaskMAINTENANCE"));
    }
}
