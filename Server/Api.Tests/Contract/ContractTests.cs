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
using System.Net.Http.Headers;
using System.Text.Json;
using Gaeco.BcfMaint.Api.Tests.Infrastructure;
using Gaeco.BcfMaint.Api.Tests.Integration;

namespace Gaeco.BcfMaint.Api.Tests.Contract;

/// <summary>
/// T10 / PBI 10000: every operation of the pinned BCF API 3.0 and Foundation OpenAPI is called, and every
/// JSON response is validated against the buildingSMART JSON schemas (GitHub, release_3_0 / v1.1).
/// The test fails when an operation of the OpenAPI file is not exercised.
/// </summary>
public sealed class ContractTests : IAsyncLifetime
{
    private readonly TestApp _app = new();
    private readonly JsonSchemaValidator _bcf = new(Path.Combine(JsonSchemaValidator.SpecDirectory, "bcf-api-3.0-schemas"));
    private readonly JsonSchemaValidator _foundation = new(Path.Combine(JsonSchemaValidator.SpecDirectory, "foundation-api-1.1-schemas"));
    private readonly HashSet<string> _covered = [];
    private readonly List<string> _violations = [];
    private HttpClient _client = null!;
    private string _project = string.Empty;

    public async Task InitializeAsync()
    {
        _project = await _app.ProjectAsync();
        _client = _app.As();
    }

    public Task DisposeAsync()
    {
        _app.Dispose();
        return Task.CompletedTask;
    }

    private async Task<JsonElement> Call(HttpMethod method, string template, string url, HttpContent? body, HttpStatusCode expected,
        string? schema = null, bool list = false, JsonSchemaValidator? validator = null)
    {
        _covered.Add($"{method.Method} {template}");
        var response = await _client.SendAsync(new HttpRequestMessage(method, url) { Content = body });
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(expected, $"{method} {url}: {text}");
        if (schema is null || string.IsNullOrWhiteSpace(text))
            return default;

        var json = JsonDocument.Parse(text).RootElement.Clone();
        var items = list ? json.EnumerateArray().ToList() : [json];
        foreach (var item in items)
            _violations.AddRange((validator ?? _bcf).Validate(item, schema).Select(v => $"{method} {template}: {v}"));
        return json;
    }

    private static StringContent Json(object value) =>
        new(JsonSerializer.Serialize(value, HttpExtensions.Json), System.Text.Encoding.UTF8, "application/json");

    [Fact]
    public async Task Uploaded_files_come_back_as_downloads_the_browser_does_not_sniff()
    {
        var p = $"/bcf/3.0/projects/{_project}";
        var topic = await (await _client.PostAsync($"{p}/topics", Json(new
        {
            topic_type = "Mangel",
            title = "Anhang",
            bim_snippet = new { snippet_type = "json", is_external = false, reference = "snippet", reference_schema = "https://json-schema.org/draft/2020-12/schema" },
        }))).JsonAsync();
        var t = $"{p}/topics/{topic.GetProperty("guid").GetString()}";
        var html = "<script>alert(1)</script>"u8.ToArray();

        var snippet = new ByteArrayContent(html);
        snippet.Headers.ContentType = new MediaTypeHeaderValue("text/html");
        (await _client.PutAsync($"{t}/snippet", snippet)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var upload = await (await _client.PostAsync($"{t}/documents", HttpExtensions.File("bericht.html", html, "text/html"))).JsonAsync();

        foreach (var url in new[] { $"{t}/snippet", $"{p}/documents/{upload.GetProperty("guid").GetString()}" })
        {
            var response = await _client.GetAsync(url);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, url);
            response.Content.Headers.ContentType!.MediaType.ShouldBe("application/octet-stream", url);
            response.Content.Headers.ContentDisposition!.DispositionType.ShouldBe("attachment", url);
            response.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"], url);
        }
    }

    [Fact]
    public async Task Every_operation_answers_according_to_the_schemas()
    {
        const string b = "/bcf/{version}/projects";
        var p = $"/bcf/3.0/projects/{_project}";

        // Foundation
        await Call(HttpMethod.Get, "/foundation/versions", "/foundation/versions", null, HttpStatusCode.OK, "versions_GET.json", validator: _foundation);
        await Call(HttpMethod.Get, "/foundation/1.0/auth", "/foundation/1.1/auth", null, HttpStatusCode.OK, "auth_GET.json", validator: _foundation);
        await Call(HttpMethod.Get, "/foundation/1.0/current-user", "/foundation/1.1/current-user", null, HttpStatusCode.OK, "user_GET.json", validator: _foundation);

        // Projects
        await Call(HttpMethod.Get, b, "/bcf/3.0/projects?includeAuthorization=true", null, HttpStatusCode.OK, "Project/project_GET.json", list: true);
        await Call(HttpMethod.Get, b + "/{project_id}", p, null, HttpStatusCode.OK, "Project/project_GET.json");
        await Call(HttpMethod.Put, b + "/{project_id}", p, Json(new { name = "ekkodale Headquarter (BCF)" }), HttpStatusCode.OK, "Project/project_GET.json");
        await Call(HttpMethod.Get, b + "/{project_id}/extensions", $"{p}/extensions", null, HttpStatusCode.OK, "Project/extensions_GET.json");
        await Call(HttpMethod.Get, b + "/{project_id}/files_information", $"{p}/files_information", null, HttpStatusCode.OK,
            "Collaboration/File/project_file_information.json", list: true);

        // Topics
        var topic = await Call(HttpMethod.Post, b + "/{project_id}/topics", $"{p}/topics", Json(new
        {
            topic_type = "Störung",
            title = "Tür klemmt",
            priority = "Hoch",
            labels = new[] { "330 Türen, Tore, Fenster, Sonnenschutz" },
            stage = "Betrieb",
            due_date = "2026-12-01T00:00:00Z",
            bim_snippet = new { snippet_type = "json", is_external = false, reference = "snippet", reference_schema = "https://json-schema.org/draft/2020-12/schema" },
        }), HttpStatusCode.Created, "Collaboration/Topic/topic_GET.json");
        var t = $"{p}/topics/{topic.GetProperty("guid").GetString()}";
        var other = await Call(HttpMethod.Post, b + "/{project_id}/topics", $"{p}/topics", Json(new { topic_type = "Mangel", title = "Duplikat" }),
            HttpStatusCode.Created, "Collaboration/Topic/topic_GET.json");

        await Call(HttpMethod.Get, b + "/{project_id}/topics", $"{p}/topics?$filter=topic_type eq 'Störung' and labels/any(l: l eq '330 Türen, Tore, Fenster, Sonnenschutz')&$orderby=creation_date desc&$top=10&includeAuthorization=true",
            null, HttpStatusCode.OK, "Collaboration/Topic/topic_GET.json", list: true);
        await Call(HttpMethod.Get, b + "/{project_id}/topics/{topic_id}", $"{t}?includeAuthorization=true", null, HttpStatusCode.OK, "Collaboration/Topic/topic_GET.json");
        await Call(HttpMethod.Put, b + "/{project_id}/topics/{topic_id}", t, Json(new
        {
            topic_type = "Störung",
            topic_status = "Angenommen",
            title = "Tür klemmt stark",
            priority = "Kritisch",
            labels = new[] { "330 Türen, Tore, Fenster, Sonnenschutz" },
            stage = "Betrieb",
            bim_snippet = new { snippet_type = "json", is_external = false, reference = "snippet", reference_schema = "https://json-schema.org/draft/2020-12/schema" },
        }), HttpStatusCode.OK, "Collaboration/Topic/topic_GET.json");

        var snippet = new ByteArrayContent("{\"task\":\"Türschließer tauschen\"}"u8.ToArray());
        snippet.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        await Call(HttpMethod.Put, b + "/{project_id}/topics/{topic_id}/snippet", $"{t}/snippet", snippet, HttpStatusCode.OK);
        await Call(HttpMethod.Get, b + "/{project_id}/topics/{topic_id}/snippet", $"{t}/snippet", null, HttpStatusCode.OK);

        // Files
        await Call(HttpMethod.Put, b + "/{project_id}/topics/{topic_id}/files", $"{t}/files",
            Json(new[] { new { ifc_project = "1rqhtpJLX6rRbEvetmxT6w", filename = "Buero_Friedrichstrasse_gaeco_2.ifc", reference = TestApp.FileNode.ToString() } }),
            HttpStatusCode.OK, "Collaboration/File/file_GET.json", list: true);
        await Call(HttpMethod.Get, b + "/{project_id}/topics/{topic_id}/files", $"{t}/files", null, HttpStatusCode.OK, "Collaboration/File/file_GET.json", list: true);

        // Viewpoints
        var viewpoint = await Call(HttpMethod.Post, b + "/{project_id}/topics/{topic_id}/viewpoints", $"{t}/viewpoints", Json(new
        {
            index = 1,
            perspective_camera = new
            {
                camera_view_point = new { x = 1, y = 2, z = 3 }, camera_direction = new { x = 0, y = 1, z = 0 },
                camera_up_vector = new { x = 0, y = 0, z = 1 }, field_of_view = 60, aspect_ratio = 1.5,
            },
            lines = new[] { new { start_point = new { x = 0, y = 0, z = 0 }, end_point = new { x = 1, y = 1, z = 1 } } },
            clipping_planes = new[] { new { location = new { x = 0, y = 0, z = 1 }, direction = new { x = 0, y = 0, z = 1 } } },
            bitmaps = new[]
            {
                new
                {
                    bitmap_type = "png", bitmap_data = Convert.ToBase64String(TestImages.Png), location = new { x = 0, y = 0, z = 0 },
                    normal = new { x = 0, y = 0, z = 1 }, up = new { x = 0, y = 1, z = 0 }, height = 1.0,
                },
            },
            snapshot = new { snapshot_type = "png", snapshot_data = Convert.ToBase64String(TestImages.Png) },
            components = new
            {
                selection = new[] { new { ifc_guid = "2q4nLJ1rb158REUD0Q0Dq7" } },
                coloring = new[] { new { color = "#ff0000", components = new[] { new { ifc_guid = "2q4nLJ1rb158REUD0Q0Dq7" } } } },
                visibility = new
                {
                    default_visibility = true,
                    exceptions = new[] { new { ifc_guid = "3QhtCqLJDAuP8_3chsQQwq" } },
                    view_setup_hints = new { spaces_visible = false, space_boundaries_visible = false, openings_visible = true },
                },
            },
        }), HttpStatusCode.Created, "Collaboration/Viewpoint/viewpoint_GET.json");
        var v = $"{t}/viewpoints/{viewpoint.GetProperty("guid").GetString()}";
        var bitmap = viewpoint.GetProperty("bitmaps")[0].GetProperty("guid").GetString();

        await Call(HttpMethod.Get, b + "/{project_id}/topics/{topic_id}/viewpoints", $"{t}/viewpoints?includeAuthorization=true", null, HttpStatusCode.OK,
            "Collaboration/Viewpoint/viewpoint_GET.json", list: true);
        await Call(HttpMethod.Get, b + "/{project_id}/topics/{topic_id}/viewpoints/{viewpoint_id}", v, null, HttpStatusCode.OK, "Collaboration/Viewpoint/viewpoint_GET.json");
        await Call(HttpMethod.Get, b + "/{project_id}/topics/{topic_id}/viewpoints/{viewpoint_id}/snapshot", $"{v}/snapshot", null, HttpStatusCode.OK);
        await Call(HttpMethod.Get, b + "/{project_id}/topics/{topic_id}/viewpoints/{viewpoint_id}/bitmaps/{bitmap_id}", $"{v}/bitmaps/{bitmap}", null, HttpStatusCode.OK);
        await Call(HttpMethod.Get, b + "/{project_id}/topics/{topic_id}/viewpoints/{viewpoint_id}/selection", $"{v}/selection", null, HttpStatusCode.OK,
            "Collaboration/Viewpoint/selection_GET.json");
        await Call(HttpMethod.Get, b + "/{project_id}/topics/{topic_id}/viewpoints/{viewpoint_id}/coloring", $"{v}/coloring", null, HttpStatusCode.OK,
            "Collaboration/Viewpoint/coloring_GET.json");
        await Call(HttpMethod.Get, b + "/{project_id}/topics/{topic_id}/viewpoints/{viewpoint_id}/visibility", $"{v}/visibility", null, HttpStatusCode.OK,
            "Collaboration/Viewpoint/visibility_GET.json");

        // Comments
        var comment = await Call(HttpMethod.Post, b + "/{project_id}/topics/{topic_id}/comments", $"{t}/comments",
            Json(new { comment = "Schließer prüfen", viewpoint_guid = viewpoint.GetProperty("guid").GetString() }), HttpStatusCode.Created,
            "Collaboration/Comment/comment_GET.json");
        var c = $"{t}/comments/{comment.GetProperty("guid").GetString()}";
        await Call(HttpMethod.Get, b + "/{project_id}/topics/{topic_id}/comments", $"{t}/comments?$filter=author eq 'operator@test'&$orderby=date&includeAuthorization=true",
            null, HttpStatusCode.OK, "Collaboration/Comment/comment_GET.json", list: true);
        await Call(HttpMethod.Get, b + "/{project_id}/topics/{topic_id}/comments/{comment_id}", c, null, HttpStatusCode.OK, "Collaboration/Comment/comment_GET.json");
        await Call(HttpMethod.Put, b + "/{project_id}/topics/{topic_id}/comments/{comment_id}", c, Json(new { comment = "Schließer tauschen" }), HttpStatusCode.OK,
            "Collaboration/Comment/comment_GET.json");

        // Related topics
        await Call(HttpMethod.Put, b + "/{project_id}/topics/{topic_id}/related_topics", $"{t}/related_topics",
            Json(new[] { new { related_topic_guid = other.GetProperty("guid").GetString() } }), HttpStatusCode.OK,
            "Collaboration/RelatedTopic/related_topic_GET.json", list: true);
        await Call(HttpMethod.Get, b + "/{project_id}/topics/{topic_id}/related_topics", $"{t}/related_topics", null, HttpStatusCode.OK,
            "Collaboration/RelatedTopic/related_topic_GET.json", list: true);

        // Documents and references
        var document = await Call(HttpMethod.Post, b + "/{project_id}/topics/{topic_id}/documents", $"{t}/documents",
            HttpExtensions.File("protokoll.pdf", "%PDF-1.4"u8.ToArray(), "application/pdf"), HttpStatusCode.Created, "Collaboration/Document/document_GET.json");
        var documentGuid = document.GetProperty("guid").GetString();
        await Call(HttpMethod.Get, b + "/{project_id}/topics/{topic_id}/documents", $"{t}/documents", null, HttpStatusCode.OK,
            "Collaboration/Document/document_GET.json", list: true);
        await Call(HttpMethod.Get, b + "/{project_id}/documents/{document_id}", $"{p}/documents/{documentGuid}", null, HttpStatusCode.OK);
        var reference = await Call(HttpMethod.Post, b + "/{project_id}/topics/{topic_id}/document_references", $"{t}/document_references",
            Json(new { url = "https://example.com/datenblatt.pdf", description = "Datenblatt" }), HttpStatusCode.Created,
            "Collaboration/DocumentReference/document_reference_GET.json");
        await Call(HttpMethod.Put, b + "/{project_id}/topics/{topic_id}/document_references/{document_reference_id}",
            $"{t}/document_references/{reference.GetProperty("guid").GetString()}", Json(new { document_guid = documentGuid, description = "Prüfprotokoll" }),
            HttpStatusCode.OK, "Collaboration/DocumentReference/document_reference_GET.json");
        await Call(HttpMethod.Get, b + "/{project_id}/topics/{topic_id}/document_references", $"{t}/document_references", null, HttpStatusCode.OK,
            "Collaboration/DocumentReference/document_reference_GET.json", list: true);

        // Events
        await Call(HttpMethod.Get, b + "/{project_id}/topics/events", $"{p}/topics/events?$filter=type eq 'status_updated'&$top=50", null, HttpStatusCode.OK,
            "Collaboration/Events/topic_event_GET.json", list: true);
        await Call(HttpMethod.Get, b + "/{project_id}/topics/{topic_id}/events", $"{t}/events?$orderby=date desc", null, HttpStatusCode.OK,
            "Collaboration/Events/topic_event_GET.json", list: true);
        await Call(HttpMethod.Get, b + "/{project_id}/topics/comments/events", $"{p}/topics/comments/events", null, HttpStatusCode.OK,
            "Collaboration/Events/comment_event_GET.json", list: true);
        await Call(HttpMethod.Get, b + "/{project_id}/topics/{topic_id}/comments/{comment_id}/events", $"{c}/events", null, HttpStatusCode.OK,
            "Collaboration/Events/comment_event_GET.json", list: true);

        // Deletes last
        await Call(HttpMethod.Delete, b + "/{project_id}/topics/{topic_id}/comments/{comment_id}", c, null, HttpStatusCode.OK);
        await Call(HttpMethod.Delete, b + "/{project_id}/topics/{topic_id}/viewpoints/{viewpoint_id}", v, null, HttpStatusCode.OK);
        await Call(HttpMethod.Delete, b + "/{project_id}/topics/{topic_id}", t, null, HttpStatusCode.OK);
        await Call(HttpMethod.Get, b + "/{project_id}/topics/{topic_id}", t, null, HttpStatusCode.NotFound, "error.json");

        _violations.ShouldBeEmpty();
        Uncovered().ShouldBeEmpty();
    }

    /// <summary>Operations of the pinned OpenAPI files not called above (dynamic client registration is deliberately not offered).</summary>
    private IEnumerable<string> Uncovered()
    {
        foreach (var file in new[] { "bcf-api-3.0.openapi.json", "foundation-api-1.0.openapi.json" })
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(JsonSchemaValidator.SpecDirectory, file)));
            foreach (var path in document.RootElement.GetProperty("paths").EnumerateObject())
            foreach (var operation in path.Value.EnumerateObject().Where(o => o.Name != "parameters"))
            {
                var key = $"{operation.Name.ToUpperInvariant()} {path.Name}";
                if (path.Name != "/{registerClientPath}" && !_covered.Contains(key))
                    yield return key;
            }
        }
    }

    [Fact]
    public async Task Errors_use_the_foundation_format()
    {
        var anonymous = _app.CreateClient();
        var unauthorized = await anonymous.GetAsync("/bcf/3.0/projects");
        unauthorized.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        _bcf.Validate(await unauthorized.JsonAsync(), "error.json").ShouldBeEmpty();

        var wrongVersion = await _client.GetAsync("/bcf/2.1/projects");
        wrongVersion.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        _bcf.Validate(await wrongVersion.JsonAsync(), "error.json").ShouldBeEmpty();

        var badFilter = await _client.GetAsync($"/bcf/3.0/projects/{_project}/topics?$filter=unknown eq 'x'");
        badFilter.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await badFilter.JsonAsync()).GetProperty("message").GetString()!.ShouldContain("unknown");

        var badValue = await _client.PostAsync($"/bcf/3.0/projects/{_project}/topics", Json(new { topic_type = "Clash", title = "x" }));
        badValue.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        _bcf.Validate(await badValue.JsonAsync(), "error.json").ShouldBeEmpty();

        var guid = Guid.NewGuid().ToString();
        (await _client.PostAsync($"/bcf/3.0/projects/{_project}/topics", Json(new { guid, topic_type = "Mangel", title = "x" }))).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await _client.PostAsync($"/bcf/3.0/projects/{_project}/topics", Json(new { guid, topic_type = "Mangel", title = "x" }))).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Viewpoint rules of BCF 3.0
        var topic = (await (await _client.PostAsync($"/bcf/3.0/projects/{_project}/topics", Json(new { topic_type = "Mangel", title = "vp" }))).JsonAsync()).GetProperty("guid").GetString();
        (await _client.PostAsync($"/bcf/3.0/projects/{_project}/topics/{topic}/viewpoints", Json(new { index = 1 }))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await _client.PostAsync($"/bcf/3.0/projects/{_project}/topics/{topic}/viewpoints",
            Json(new { snapshot = new { snapshot_type = "png", snapshot_data = Convert.ToBase64String(TestImages.Png) }, components = new { selection = new[] { new { ifc_guid = "x" } } } })))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        // document reference: url xor document_guid
        (await _client.PostAsync($"/bcf/3.0/projects/{_project}/topics/{topic}/document_references", Json(new { description = "nichts" }))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Versions_list_foundation_and_bcf_with_absolute_base_urls()
    {
        var versions = await (await _app.CreateClient().GetAsync("/foundation/versions")).JsonAsync();
        var list = versions.GetProperty("versions").EnumerateArray().ToList();
        list.ShouldContain(x => x.GetProperty("api_id").GetString() == "foundation" && x.GetProperty("version_id").GetString() == "1.1"
                                && x.GetProperty("api_base_url").GetString() == "https://bcf.test/foundation/1.1");
        list.ShouldContain(x => x.GetProperty("api_id").GetString() == "bcf" && x.GetProperty("version_id").GetString() == "3.0"
                                && x.GetProperty("api_base_url").GetString() == "https://bcf.test/bcf/3.0");

        var auth = await (await _app.CreateClient().GetAsync("/foundation/1.1/auth")).JsonAsync();
        auth.GetProperty("oauth2_token_url").GetString().ShouldBe("http://keycloak.test/realms/gaeco/protocol/openid-connect/token");
        auth.GetProperty("supported_oauth2_flows").EnumerateArray().Select(f => f.GetString()).ShouldBe(["authorization_code_grant"]);
    }
}
