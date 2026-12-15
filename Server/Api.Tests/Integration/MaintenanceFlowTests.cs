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
using Gaeco.BcfMaint.Api.Tests.Infrastructure;
using Gaeco.BcfMaint.Domain.Bcf;
using Gaeco.Graph.Contracts;

namespace Gaeco.BcfMaint.Api.Tests.Integration;

/// <summary>USEC-001 10.2: T1-T5, T7, T8, E3 through the BCF API, checked on the outbox (the graph side).</summary>
public sealed class MaintenanceFlowTests : IAsyncLifetime
{
    private const string Maint = "https://spec.industrialontologies.org/ontology/maintenance/Maintenance/";
    private readonly TestApp _app = new();
    private string _project = string.Empty;

    public async Task InitializeAsync() => _project = await _app.ProjectAsync();

    public Task DisposeAsync()
    {
        _app.Dispose();
        return Task.CompletedTask;
    }

    private string Topics => $"/bcf/3.0/projects/{_project}/topics";

    private async Task<Guid> ReportFaultAsync(string ifcGuid = "2q4nLJ1rb158REUD0Q0Dq7", string priority = "Kritisch")
    {
        var response = await _app.As("melder@test", "reporter").PostJsonAsync($"/api/projects/{_project}/reports", new
        {
            title = "Tür schließt nicht",
            topic_type = "Störung",
            priority,
            labels = new[] { "330 Türen, Tore, Fenster, Sonnenschutz" },
            ifc_guid = ifcGuid,
            perspective_camera = new
            {
                camera_view_point = new { x = 1.0, y = 2.0, z = 3.0 },
                camera_direction = new { x = 0.0, y = 1.0, z = 0.0 },
                camera_up_vector = new { x = 0.0, y = 0.0, z = 1.0 },
                field_of_view = 60.0,
                aspect_ratio = 1.5,
            },
            snapshot_png_base64 = Convert.ToBase64String(TestImages.Png),
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return Guid.Parse((await response.JsonAsync()).GetProperty("guid").GetString()!);
    }

    private async Task<HttpResponseMessage> SetStatusAsync(Guid topic, string status, string role = "operator", string? comment = null) =>
        await _app.As($"{role}@test", role).PostJsonAsync($"/api/projects/{_project}/topics/{topic}/status", new { topic_status = status, comment });

    private async Task UploadProofAsync(Guid topic)
    {
        var provider = _app.As("dienstleister@test", "provider");
        var upload = await provider.PostAsync($"{Topics}/{topic}/documents", HttpExtensions.File("pruefprotokoll.pdf", "%PDF-1.4 test"u8.ToArray(), "application/pdf"));
        upload.StatusCode.ShouldBe(HttpStatusCode.Created, await upload.Content.ReadAsStringAsync());
        var document = (await upload.JsonAsync()).GetProperty("guid").GetString();
        var reference = await provider.PostJsonAsync($"{Topics}/{topic}/document_references", new { document_guid = document, description = "Prüfprotokoll" });
        reference.StatusCode.ShouldBe(HttpStatusCode.Created, await reference.Content.ReadAsStringAsync());
    }

    private static Dictionary<string, JsonElement> Payload(Domain.Models.OutboxMessage message) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(message.Payload)!;

    private static string? Classification(Domain.Models.OutboxMessage message) =>
        message.EventType == GraphEventTypes.NodeUpserted ? Payload(message)["Classification"].GetString() : null;

    [Fact]
    public async Task T1_fault_report_links_the_element_and_writes_failure_event_and_failed_state()
    {
        var topic = await ReportFaultAsync();
        var outbox = await _app.OutboxAsync(topic);

        var link = outbox.Single(m => Classification(m) == BcfVocabulary.TopicReference);
        Payload(link)["NodeId"].GetString().ShouldBe(BcfVocabulary.TopicNodeId(topic).ToString());
        var isAbout = outbox.Where(m => m.EventType == GraphEventTypes.RelationUpserted && m.Payload.Contains(BcfVocabulary.IsAbout)).ShouldHaveSingleItem();
        isAbout.Payload.ShouldContain(TestApp.Door.ToString());

        outbox.Count(m => Classification(m) == Maint + "FailureEvent").ShouldBe(1);
        outbox.Count(m => Classification(m) == Maint + "FailedState").ShouldBe(1); // priority Kritisch
        outbox.ShouldContain(m => m.Payload.Contains(Maint + "hasMaintenanceState") && Payload(m)["Subject"].GetString() == TestApp.Door.ToString());

        var stored = await _app.As().GetAsync($"{Topics}/{topic}/viewpoints");
        var viewpoint = (await stored.JsonAsync()).EnumerateArray().ShouldHaveSingleItem();
        viewpoint.GetProperty("snapshot").GetProperty("snapshot_type").GetString().ShouldBe("png");
        _app.Storage.Objects.Keys.ShouldContain(k => k.EndsWith("snapshot.png"));
    }

    [Fact]
    public async Task T1_fault_with_normal_priority_degrades_the_element()
    {
        var topic = await ReportFaultAsync(priority: "Normal");
        (await _app.OutboxAsync(topic)).Count(m => Classification(m) == Maint + "DegradedState").ShouldBe(1);
    }

    [Fact]
    public async Task T2_acceptance_creates_exactly_one_task_and_order_even_when_repeated()
    {
        var topic = await ReportFaultAsync();
        (await SetStatusAsync(topic, "Angenommen")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SetStatusAsync(topic, "Angenommen")).StatusCode.ShouldBe(HttpStatusCode.OK); // no change, no second order

        var outbox = await _app.OutboxAsync(topic);
        var tasks = outbox.Where(m => (Classification(m) ?? "").EndsWith("IfcTaskMAINTENANCE")).ToList();
        tasks.Count.ShouldBe(1);
        Payload(tasks[0])["NodeId"].GetString().ShouldBe(MaintenanceGraphPlanner.TaskNodeId(topic).ToString());
        outbox.Count(m => (Classification(m) ?? "").EndsWith("IfcProjectOrderMAINTENANCEWORKORDER")).ShouldBe(1);
        // The class carries the predefined type; the IFC 4.3 guideline has no PredefinedType, and the router rejects it.
        outbox.ShouldNotContain(m => m.Payload.Contains("/prop/PredefinedType"));
        outbox.ShouldContain(m => m.Payload.Contains("https://gaeco.ekkodale.com/ontology/blink#requests"));
        outbox.ShouldContain(m => m.Payload.Contains("https://gaeco.ekkodale.com/ontology/hasAssignedElement") && m.Payload.Contains(TestApp.Door.ToString()));
    }

    [Fact]
    public async Task T3_done_with_proof_creates_one_activity_and_restores_operating_state()
    {
        var topic = await ReportFaultAsync();
        await SetStatusAsync(topic, "Angenommen");
        (await SetStatusAsync(topic, "In Bearbeitung", "provider")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await UploadProofAsync(topic);
        var done = await SetStatusAsync(topic, "Durchgeführt", "provider");
        done.StatusCode.ShouldBe(HttpStatusCode.OK, await done.Content.ReadAsStringAsync());

        var outbox = await _app.OutboxAsync(topic);
        var activity = outbox.Single(m => Classification(m) == Maint + "MaintenanceActivity");
        Payload(activity)["Values"].GetProperty("https://gaeco.ekkodale.com/ontology/blink/MaintenanceActivity/occurredAt").GetString().ShouldNotBeNullOrEmpty();
        outbox.ShouldContain(m => m.Payload.Contains("https://gaeco.ekkodale.com/ontology/blink#realizedBy"));
        outbox.ShouldContain(m => Classification(m) == BcfVocabulary.Document);
        outbox.ShouldContain(m => m.EventType == GraphEventTypes.RelationDeleted && m.Payload.Contains(Maint + "hasMaintenanceState"));
        outbox.Count(m => Classification(m) == Maint + "OperatingState").ShouldBe(1);
    }

    [Fact]
    public async Task BR13_another_open_fault_on_the_same_element_keeps_it_failed()
    {
        var first = await ReportFaultAsync();
        await ReportFaultAsync(); // second open fault, same door
        await SetStatusAsync(first, "Angenommen");
        await UploadProofAsync(first);
        (await SetStatusAsync(first, "Durchgeführt", "provider")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await _app.OutboxAsync(first)).ShouldNotContain(m => Classification(m) == Maint + "OperatingState");
    }

    [Fact]
    public async Task T4_done_without_proof_or_without_acceptance_is_rejected()
    {
        var topic = await ReportFaultAsync();
        await UploadProofAsync(topic);
        var withoutAcceptance = await SetStatusAsync(topic, "Durchgeführt", "provider");
        withoutAcceptance.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await withoutAcceptance.JsonAsync()).GetProperty("message").GetString()!.ShouldContain("E5");

        var other = await ReportFaultAsync();
        await SetStatusAsync(other, "Angenommen");
        var withoutProof = await SetStatusAsync(other, "Durchgeführt", "provider");
        withoutProof.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await withoutProof.JsonAsync()).GetProperty("message").GetString()!.ShouldContain("proof");
        (await _app.OutboxAsync(other)).ShouldNotContain(m => Classification(m) == Maint + "MaintenanceActivity");
    }

    [Fact]
    public async Task Done_needs_a_proof_of_its_own_topic_not_of_another_one()
    {
        var topic = await ReportFaultAsync();
        await SetStatusAsync(topic, "Angenommen");
        var other = await ReportFaultAsync();
        var provider = _app.As("dienstleister@test", "provider");
        var upload = await provider.PostAsync($"{Topics}/{other}/documents", HttpExtensions.File("fremd.pdf", "%PDF-1.4 test"u8.ToArray(), "application/pdf"));
        var foreign = (await upload.JsonAsync()).GetProperty("guid").GetString();
        (await provider.PostJsonAsync($"{Topics}/{topic}/document_references", new { document_guid = foreign })).StatusCode.ShouldBe(HttpStatusCode.Created);

        var done = await SetStatusAsync(topic, "Durchgeführt", "provider");

        done.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await done.JsonAsync()).GetProperty("message").GetString()!.ShouldContain("of this topic");
        (await _app.OutboxAsync(topic)).ShouldNotContain(m => Classification(m) == Maint + "MaintenanceActivity");

        await UploadProofAsync(topic);
        (await SetStatusAsync(topic, "Durchgeführt", "provider")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task T5_withdrawal_cancels_task_and_order_and_deletes_nothing()
    {
        var topic = await ReportFaultAsync();
        await SetStatusAsync(topic, "Angenommen");
        var withdrawn = await SetStatusAsync(topic, "Zurückgenommen", comment: "Doppelte Meldung");
        withdrawn.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await withdrawn.JsonAsync()).GetProperty("topic_status").GetString().ShouldBe("Zurückgenommen");

        var outbox = await _app.OutboxAsync(topic);
        outbox.Count(m => m.EventType == GraphEventTypes.NodeUpserted && m.Payload.Contains("\"storniert\"")).ShouldBe(2);
        outbox.ShouldNotContain(m => m.EventType == GraphEventTypes.NodeDeleted);

        var comments = await (await _app.As().GetAsync($"{Topics}/{topic}/comments")).JsonAsync();
        comments.EnumerateArray().ShouldContain(c => c.GetProperty("comment").GetString() == "Doppelte Meldung");
    }

    [Fact]
    public async Task Roles_limit_the_statuses_a_user_may_set()
    {
        var topic = await ReportFaultAsync();
        (await SetStatusAsync(topic, "Angenommen", "provider")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await SetStatusAsync(topic, "Angenommen", "reporter")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var withAuth = await (await _app.As("dienstleister@test", "provider").GetAsync($"{Topics}/{topic}?includeAuthorization=true")).JsonAsync();
        var statuses = withAuth.GetProperty("authorization").GetProperty("topic_status").EnumerateArray().Select(s => s.GetString()).ToList();
        statuses.ShouldBe(["Offen"]); // provider may only work on accepted requests
    }

    [Fact]
    public async Task T7_equipment_without_ifc_is_linked_via_authoring_tool_id()
    {
        var response = await _app.As().PostJsonAsync($"/api/projects/{_project}/reports", new
        {
            title = "AHU-01 Störmeldung",
            node_id = TestApp.Equipment,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var topic = Guid.Parse((await response.JsonAsync()).GetProperty("guid").GetString()!);

        var link = (await _app.OutboxAsync(topic)).Single(m => m.EventType == GraphEventTypes.RelationUpserted && m.Payload.Contains(BcfVocabulary.IsAbout));
        link.Payload.ShouldContain(TestApp.Equipment.ToString());
        var resolution = await _app.WithDbAsync(db => Task.FromResult(db.Topics.Single(t => t.Guid == topic).TargetResolution));
        resolution.ShouldBe("authoring_tool_id");
    }

    [Fact]
    public async Task E3_unknown_element_falls_back_to_the_building()
    {
        var response = await _app.As().PostJsonAsync(Topics, new { topic_type = "Mangel", title = "Irgendwo", reference_links = new[] { "https://example.com/x" } });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var topic = Guid.Parse((await response.JsonAsync()).GetProperty("guid").GetString()!);
        var link = (await _app.OutboxAsync(topic)).Single(m => m.EventType == GraphEventTypes.RelationUpserted && m.Payload.Contains(BcfVocabulary.IsAbout));
        link.Payload.ShouldContain(TestApp.Building.ToString());
    }

    [Fact]
    public async Task A2_viewpoint_added_later_moves_the_link_from_building_to_element()
    {
        var created = await _app.As().PostJsonAsync(Topics, new { topic_type = "Mangel", title = "Fenster" });
        var topic = Guid.Parse((await created.JsonAsync()).GetProperty("guid").GetString()!);
        var viewpoint = await _app.As().PostJsonAsync($"{Topics}/{topic}/viewpoints", new
        {
            perspective_camera = new
            {
                camera_view_point = new { x = 0, y = 0, z = 0 }, camera_direction = new { x = 1, y = 0, z = 0 },
                camera_up_vector = new { x = 0, y = 0, z = 1 }, field_of_view = 60, aspect_ratio = 1,
            },
            components = new { selection = new[] { new { ifc_guid = "3ZLJN37iz6fg7jhk10WbJ6" } } },
        });
        viewpoint.StatusCode.ShouldBe(HttpStatusCode.Created, await viewpoint.Content.ReadAsStringAsync());

        var outbox = await _app.OutboxAsync(topic);
        outbox.ShouldContain(m => m.EventType == GraphEventTypes.RelationDeleted && m.Payload.Contains(TestApp.Building.ToString()));
        outbox.ShouldContain(m => m.EventType == GraphEventTypes.RelationUpserted && m.Payload.Contains(TestApp.Window.ToString()));
    }

    [Fact]
    public async Task T8_the_graph_holds_no_status_comment_or_person()
    {
        var topic = await ReportFaultAsync();
        await _app.As().PostJsonAsync($"{Topics}/{topic}/comments", new { comment = "Persönliche Notiz von Max Mustermann" });
        await SetStatusAsync(topic, "Angenommen");

        foreach (var message in await _app.OutboxAsync())
        {
            message.Payload.ShouldNotContain("melder@test");
            message.Payload.ShouldNotContain("operator@test");
            message.Payload.ShouldNotContain("Mustermann");
            message.Payload.ShouldNotContain("\"Offen\"");
            message.Payload.ShouldNotContain("Tür schließt nicht");
        }
    }

    [Fact]
    public async Task A6_information_is_accepted_without_order()
    {
        var created = await _app.As().PostJsonAsync(Topics, new { topic_type = "Information", title = "Hinweis" });
        var topic = Guid.Parse((await created.JsonAsync()).GetProperty("guid").GetString()!);
        (await SetStatusAsync(topic, "Angenommen")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var outbox = await _app.OutboxAsync(topic);
        outbox.ShouldNotContain(m => (Classification(m) ?? "").Contains("IfcTask"));
        outbox.ShouldNotContain(m => Classification(m) == Maint + "FailureEvent");
    }

    [Fact]
    public async Task T9_outbox_survives_a_kafka_outage_without_duplicates()
    {
        var topic = await ReportFaultAsync();
        var pending = (await _app.OutboxAsync()).Count;
        _app.Sender.FailNext = 1;

        (await _app.Dispatcher.DispatchAsync(CancellationToken.None)).ShouldBe(0);
        _app.Sender.Sent.ShouldBeEmpty();
        (await _app.OutboxAsync()).ShouldAllBe(m => m.SentAt == null);

        (await _app.Dispatcher.DispatchAsync(CancellationToken.None)).ShouldBe(pending);
        (await _app.Dispatcher.DispatchAsync(CancellationToken.None)).ShouldBe(0);
        _app.Sender.Sent.Count().ShouldBe(pending);
        _app.Sender.Batches.ShouldAllBe(b => b.Completed.Mode == BatchMode.Changes && b.Events.All(e => e.BatchId == b.Completed.BatchId));
        _app.Sender.Batches.Select(b => b.Completed.BatchId).Distinct().Count().ShouldBe(_app.Sender.Batches.Count);
        (await _app.OutboxAsync()).ShouldAllBe(m => m.SentAt != null && m.BatchId != null);
        topic.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task Outbox_groups_whose_rows_interleave_across_the_read_size_go_out_whole()
    {
        // Two transactions committed alongside: their ids interleave, and the first read (500 rows) cuts both groups.
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await _app.WithDbAsync(async db =>
        {
            for (var i = 0; i < 251; i++)
            {
                foreach (var group in new[] { first, second })
                {
                    var change = GraphChanges.Node(Guid.NewGuid(), "https://example.com/Test", []) with { UseCaseId = TestApp.UseCase };
                    db.Outbox.Add(new Domain.Models.OutboxMessage
                    {
                        Group = group, UseCaseId = TestApp.UseCase, EventType = GraphEventTypes.Of(change), Payload = GraphJson.Serialize(change), CreatedAt = DateTimeOffset.UtcNow,
                    });
                }
            }

            return await db.SaveChangesAsync();
        });

        (await _app.Dispatcher.DispatchAsync(CancellationToken.None)).ShouldBe(502);

        _app.Sender.Batches.Select(b => b.Events.Count).ShouldBe([251, 251]);
        (await _app.OutboxAsync()).GroupBy(m => m.Group).ShouldAllBe(g => g.Select(m => m.BatchId).Distinct().Count() == 1);
    }

    [Fact]
    public async Task Status_shows_counts_and_errors_only_to_operators()
    {
        await ReportFaultAsync();
        _app.Sender.FailNext = 1;
        (await _app.Dispatcher.DispatchAsync(CancellationToken.None)).ShouldBe(0);

        foreach (var caller in new[] { _app.CreateClient(), _app.As("melder@test", "reporter"), _app.As("dienstleister@test", "provider") })
        {
            var status = await (await caller.GetAsync("/api/status")).JsonAsync();
            status.EnumerateObject().Select(p => p.Name).ShouldBe(["status"]);
            status.GetProperty("status").GetString().ShouldBe("degraded");
        }

        var details = await (await _app.As().GetAsync("/api/status")).JsonAsync();
        details.GetProperty("status").GetString().ShouldBe("degraded");
        details.GetProperty("outbox").GetProperty("pending").GetInt32().ShouldBeGreaterThan(0);
        details.GetProperty("outbox").GetProperty("last_error").GetString().ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task Node_viewer_tab_lists_the_requests_of_a_node()
    {
        var topic = await ReportFaultAsync();
        var tickets = await (await _app.As().GetAsync($"/api/nodes/{TestApp.Door}/topics")).JsonAsync();
        var ticket = tickets.EnumerateArray().ShouldHaveSingleItem();
        ticket.GetProperty("topic").GetProperty("guid").GetString().ShouldBe(topic.ToString());
        ticket.GetProperty("status_code").GetString().ShouldBe("open");
        ticket.GetProperty("project_id").GetString().ShouldBe(_project);
    }

    [Fact]
    public async Task Fault_report_takes_the_files_header_from_the_file_references()
    {
        var topic = await ReportFaultAsync();
        // reporters may not update files; an operator report attaches them
        var response = await _app.As().PostJsonAsync($"/api/projects/{_project}/reports", new { title = "Wand nass", ifc_guid = "3QhtCqLJDAuP8_3chsQQwq", topic_type = "Mangel" });
        var operatorTopic = (await response.JsonAsync()).GetProperty("guid").GetString();
        var files = await (await _app.As().GetAsync($"{Topics}/{operatorTopic}/files")).JsonAsync();
        var file = files.EnumerateArray().ShouldHaveSingleItem();
        file.GetProperty("ifc_project").GetString().ShouldBe("1rqhtpJLX6rRbEvetmxT6w");
        file.GetProperty("filename").GetString().ShouldBe("Buero_Friedrichstrasse_gaeco_2.ifc");
        topic.ShouldNotBe(Guid.Empty);
    }
    [Fact]
    public async Task Node_context_finds_the_project_of_the_building_above_the_element()
    {
        _app.Graph.Edges.Add(new Domain.Models.ProjectedEdge { SubjectId = TestApp.Building, PropertyUri = "http://gaeco.example.org/links#BuildingHasIfcBuilding", ObjectId = TestApp.IfcBuilding });
        _app.Graph.Edges.Add(new Domain.Models.ProjectedEdge { SubjectId = TestApp.IfcBuilding, PropertyUri = "https://gaeco.ekkodale.com/ontology/containsElement", ObjectId = TestApp.Door });
        var context = await (await _app.As().GetAsync($"/api/nodes/{TestApp.Door}/context")).JsonAsync();
        context.GetProperty("project_id").GetString().ShouldBe(_project);
        context.GetProperty("ifc_global_id").GetString().ShouldBe("2q4nLJ1rb158REUD0Q0Dq7");
    }

    [Fact]
    public async Task App_report_form_finds_the_elements_of_the_building()
    {
        _app.Graph.Edges.Add(new Domain.Models.ProjectedEdge { SubjectId = TestApp.Building, PropertyUri = "http://gaeco.example.org/links#BuildingHasIfcBuilding", ObjectId = TestApp.IfcBuilding });
        _app.Graph.Edges.Add(new Domain.Models.ProjectedEdge { SubjectId = TestApp.IfcBuilding, PropertyUri = "https://gaeco.ekkodale.com/ontology/containsElement", ObjectId = TestApp.Door });
        _app.Graph.Edges.Add(new Domain.Models.ProjectedEdge { SubjectId = TestApp.IfcBuilding, PropertyUri = "https://gaeco.ekkodale.com/ontology/containsElement", ObjectId = TestApp.Window });
        var all = await (await _app.As().GetAsync($"/api/projects/{_project}/elements")).JsonAsync();
        all.EnumerateArray().Select(e => e.GetProperty("name").GetString()).ShouldBe(["Tür 1", "Fenster 1", "ekkodale Headquarter"], ignoreOrder: true);
        var doors = await (await _app.As().GetAsync($"/api/projects/{_project}/elements?q=door")).JsonAsync();
        doors.EnumerateArray().ShouldHaveSingleItem().GetProperty("ifc_global_id").GetString().ShouldBe("2q4nLJ1rb158REUD0Q0Dq7");
    }

    [Fact]
    public async Task Report_without_camera_keeps_the_ifc_guid_in_a_valid_viewpoint()
    {
        var response = await _app.As().PostJsonAsync($"/api/projects/{_project}/reports", new { title = "Fenster klemmt", ifc_guid = "3ZLJN37iz6fg7jhk10WbJ6", topic_type = "Störung" });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var topic = (await response.JsonAsync()).GetProperty("guid").GetString();
        var viewpoints = await (await _app.As().GetAsync($"{Topics}/{topic}/viewpoints")).JsonAsync();
        var viewpoint = viewpoints.EnumerateArray().ShouldHaveSingleItem();
        viewpoint.TryGetProperty("perspective_camera", out _).ShouldBeTrue();
        var selection = await (await _app.As().GetAsync($"{Topics}/{topic}/viewpoints/{viewpoint.GetProperty("guid").GetString()}/selection")).JsonAsync();
        selection.GetProperty("selection")[0].GetProperty("ifc_guid").GetString().ShouldBe("3ZLJN37iz6fg7jhk10WbJ6");
    }
}

public static class TestImages
{
    /// <summary>A 1x1 PNG.</summary>
    public static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC");
}
