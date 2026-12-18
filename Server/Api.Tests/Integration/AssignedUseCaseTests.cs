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
using System.Text.Json;
using Gaeco.BcfMaint.Api.Bcf;
using Gaeco.BcfMaint.Api.Messaging;
using Gaeco.BcfMaint.Api.Services;
using Gaeco.BcfMaint.Api.Tests.Infrastructure;
using Gaeco.BcfMaint.Domain.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Gaeco.BcfMaint.Api.Tests.Integration;

/// <summary>bcfMaint shows and writes only the use cases assigned to it, as the graph projection lists them.</summary>
public sealed class AssignedUseCaseTests : IAsyncLifetime
{
    private static readonly Guid Other = Guid.Parse("9a1c2b3d-4e5f-4a6b-8c7d-0e1f2a3b4c5d");
    private static readonly Guid OtherBuilding = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");

    private static readonly string Clinic = $"Medical Clinic ({TestApp.UseCase:D})";

    private readonly TestApp _app = new();

    public async Task InitializeAsync()
    {
        await _app.SeedGraphAsync();
        _app.Graph.Of(Other).Nodes.Add(new ProjectedNode
        {
            Id = OtherBuilding, ClassificationIdentifier = "https://ibpdi.org/ontology/2.0/Building", Name = "Zweites Gebäude",
        });
    }

    public Task DisposeAsync()
    {
        _app.Dispose();
        return Task.CompletedTask;
    }

    private async Task<List<JsonElement>> ProjectsAsync(string path = "/bcf/3.0/projects") =>
        [.. (await (await _app.As().GetAsync(path)).JsonAsync()).EnumerateArray()];

    private static string Name(JsonElement project) => project.GetProperty("name").GetString()!;

    private async Task<string> OtherProjectAsync() =>
        (await ProjectsAsync($"/api/use-cases/{Other}/projects")).ShouldHaveSingleItem().GetProperty("project_id").GetString()!;

    [Fact]
    public async Task Only_the_buildings_of_assigned_use_cases_have_projects()
    {
        _app.UseCaseNames.Name(Other, "Demo");
        (await ProjectsAsync()).Select(Name).ShouldBe([Clinic]);
        (await _app.As().GetAsync($"/api/use-cases/{Other}/projects")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        _app.UseCases.Assign(TestApp.UseCase, Other);
        (await ProjectsAsync()).Select(Name).ShouldBe([Clinic, "Zweites Gebäude (Demo)"], ignoreOrder: true);
        (await ProjectsAsync($"/api/use-cases/{Other}/projects")).Select(Name).ShouldBe(["Zweites Gebäude (Demo)"]);
        var useCases = await (await _app.As().GetAsync("/api/use-cases")).JsonAsync();
        useCases.EnumerateArray().Select(u => Guid.Parse(u.GetProperty("id").GetString()!)).ShouldBe([TestApp.UseCase, Other], ignoreOrder: true);

        var other = await OtherProjectAsync();
        _app.UseCases.Assign(TestApp.UseCase);
        (await ProjectsAsync()).Select(Name).ShouldBe([Clinic]);
        (await _app.As().GetAsync($"/bcf/3.0/projects/{other}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_project_is_named_after_its_building_and_use_case_once_its_name_is_known()
    {
        _app.UseCases.Assign(TestApp.UseCase, Other);
        (await ProjectsAsync()).Select(Name).ShouldBe([Clinic, $"Zweites Gebäude ({Other:D})"], ignoreOrder: true);

        _app.UseCaseNames.Name(Other, "Demo");
        (await ProjectsAsync()).Select(Name).ShouldBe([Clinic, "Zweites Gebäude (Demo)"], ignoreOrder: true);
    }

    [Fact]
    public async Task A_report_goes_to_the_use_case_of_its_project()
    {
        _app.UseCases.Assign(TestApp.UseCase, Other);
        var project = await OtherProjectAsync();

        var response = await _app.As().PostJsonAsync($"/api/projects/{project}/reports", new { title = "Heizung kalt", topic_type = "Störung" });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());

        var outbox = await _app.OutboxAsync();
        outbox.ShouldNotBeEmpty();
        outbox.ShouldAllBe(m => m.Payload.Contains(Other.ToString()));

        var tickets = await (await _app.As().GetAsync($"/api/nodes/{OtherBuilding}/topics?use_case={Other}")).JsonAsync();
        Guid.Parse(tickets.EnumerateArray().ShouldHaveSingleItem().GetProperty("use_case_id").GetString()!).ShouldBe(Other);
        var context = await (await _app.As().GetAsync($"/api/nodes/{OtherBuilding}/context")).JsonAsync();
        context.GetProperty("project_id").GetString().ShouldBe(project);
        Guid.Parse(context.GetProperty("use_case_id").GetString()!).ShouldBe(Other);
    }

    [Fact]
    public async Task A_hidden_use_case_keeps_its_rows_but_serves_nothing()
    {
        _app.UseCases.Assign(TestApp.UseCase, Other);
        var project = await OtherProjectAsync();
        var report = await _app.As().PostJsonAsync($"/api/projects/{project}/reports", new { title = "Heizung kalt", topic_type = "Störung" });
        report.StatusCode.ShouldBe(HttpStatusCode.Created, await report.Content.ReadAsStringAsync());

        _app.UseCases.Assign(TestApp.UseCase);

        (await _app.As().GetAsync($"/api/nodes/{OtherBuilding}/context")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await (await _app.As().GetAsync($"/api/nodes/{OtherBuilding}/topics")).JsonAsync()).EnumerateArray().ShouldBeEmpty();
        (await _app.As().GetAsync($"/api/nodes/{OtherBuilding}/topics?use_case={Other}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _app.As().GetAsync($"/api/projects/by-building/{OtherBuilding}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _app.As().GetAsync($"/api/projects/{project}/elements")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _app.As().GetAsync($"/bcf/3.0/projects/{project}/topics")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        _app.UseCases.Assign(TestApp.UseCase, Other);
        (await (await _app.As().GetAsync($"/bcf/3.0/projects/{project}/topics")).JsonAsync()).EnumerateArray().ShouldHaveSingleItem();
    }

    private async Task<int> ReportInOtherThenWithdrawAsync()
    {
        _app.UseCases.Assign(TestApp.UseCase, Other);
        var project = await OtherProjectAsync();
        var response = await _app.As().PostJsonAsync($"/api/projects/{project}/reports", new { title = "Heizung kalt", topic_type = "Störung" });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        _app.UseCases.Assign(TestApp.UseCase);

        var again = await _app.As().PostJsonAsync($"/api/projects/{project}/reports", new { title = "Heizung kalt", topic_type = "Störung" });
        again.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        return (await _app.OutboxAsync()).Count;
    }

    [Fact]
    public async Task Changes_for_a_use_case_withdrawn_before_sending_wait_until_it_is_assigned_again()
    {
        var held = await ReportInOtherThenWithdrawAsync();
        held.ShouldBeGreaterThan(0);

        // The other use case's changes go out meanwhile.
        var project = await _app.ProjectAsync();
        var report = await _app.As().PostJsonAsync($"/api/projects/{project}/reports", new { title = "Fenster klemmt", topic_type = "Störung" });
        report.StatusCode.ShouldBe(HttpStatusCode.Created, await report.Content.ReadAsStringAsync());
        var sent = await _app.Dispatcher.DispatchAsync(CancellationToken.None);
        sent.ShouldBeGreaterThan(0);

        _app.Sender.Batches.ShouldAllBe(b => b.Completed.UseCaseId == TestApp.UseCase);
        (await _app.OutboxAsync()).Where(m => m.UseCaseId == Other).ShouldAllBe(m => m.SentAt == null && m.BatchId == null);
        _app.Dispatcher.Status.Pending.ShouldBe(0);

        _app.UseCases.Assign(TestApp.UseCase, Other);
        (await _app.Dispatcher.DispatchAsync(CancellationToken.None)).ShouldBe(held);

        _app.Sender.Batches.Last().Completed.UseCaseId.ShouldBe(Other);
        (await _app.OutboxAsync()).ShouldAllBe(m => m.SentAt != null && m.BatchId != null);
    }

    [Fact]
    public async Task Changes_for_a_use_case_deleted_before_sending_are_dropped()
    {
        await ReportInOtherThenWithdrawAsync();
        using var scope = _app.Services.CreateScope();
        var held = ActivatorUtilities.CreateInstance<HeldOutboxGroups>(scope.ServiceProvider);
        (await held.HeldUseCasesAsync(CancellationToken.None)).ShouldBe([Other]);

        await held.ForgetAsync(Other, CancellationToken.None);

        (await held.HeldUseCasesAsync(CancellationToken.None)).ShouldBeEmpty();
        (await _app.OutboxAsync()).ShouldAllBe(m => m.SentAt != null && m.BatchId == null && m.LastError!.Contains("deleted"));
        (await _app.Dispatcher.DispatchAsync(CancellationToken.None)).ShouldBe(0);
        _app.Sender.Batches.ShouldBeEmpty();
    }

    [Fact]
    public async Task Nothing_is_shown_or_written_while_the_use_cases_are_not_known()
    {
        var project = (await ProjectsAsync()).ShouldHaveSingleItem().GetProperty("project_id").GetString();
        _app.UseCases.Unlist();

        (await _app.As().GetAsync("/bcf/3.0/projects")).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        var report = await _app.As().PostJsonAsync($"/api/projects/{project}/reports", new { title = "Heizung kalt", topic_type = "Störung" });
        report.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public void A_graph_change_requires_an_assigned_use_case()
    {
        var progress = new TestUseCases(TestApp.UseCase);
        var useCases = new AssignedUseCases(progress);

        useCases.Require(TestApp.UseCase);
        Should.Throw<BcfException>(() => useCases.Require(Other)).StatusCode.ShouldBe(409);

        progress.Unlist();
        Should.Throw<BcfException>(() => useCases.Require(TestApp.UseCase)).StatusCode.ShouldBe(503);
    }

    [Fact]
    public async Task Waiting_for_the_use_cases_ends_once_they_are_listed()
    {
        var progress = new TestUseCases();
        progress.Unlist();
        var useCases = new AssignedUseCases(progress);

        var waiting = useCases.WaitListedAsync(CancellationToken.None);
        waiting.IsCompleted.ShouldBeFalse();
        progress.Assign(TestApp.UseCase);
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
