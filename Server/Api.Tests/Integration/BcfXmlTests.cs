// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Xml;
using System.Xml.Schema;
using Gaeco.BcfMaint.Api.Tests.Infrastructure;
using Gaeco.BcfMaint.Domain.Bcf;
using Gaeco.Graph.Contracts;

namespace Gaeco.BcfMaint.Api.Tests.Integration;

/// <summary>A3 / T6 / PBI 9993: BCF-XML import with validation and graph link, export, roundtrip.</summary>
public sealed class BcfXmlTests : IAsyncLifetime
{
    private readonly TestApp _app = new();
    private string _project = string.Empty;

    public async Task InitializeAsync() => _project = await _app.ProjectAsync();

    public Task DisposeAsync()
    {
        _app.Dispose();
        return Task.CompletedTask;
    }

    private static byte[] Sample(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "bcfxml", name));

    private async Task<JsonElement> ImportAsync(byte[] archive, TestApp? app = null, string? project = null)
    {
        var response = await (app ?? _app).As().PostAsync($"/api/projects/{project ?? _project}/bcfxml",
            HttpExtensions.File("issues.bcfzip", archive, "application/octet-stream"));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.JsonAsync();
    }

    [Theory]
    [InlineData("valid-3.0.bcfzip", "3.0")]
    [InlineData("valid-2.1.bcfzip", "2.1")]
    public async Task Valid_samples_are_imported_validated_and_linked(string file, string version)
    {
        var report = await ImportAsync(Sample(file));
        report.GetProperty("version").GetString().ShouldBe(version);
        report.GetProperty("rejected").GetInt32().ShouldBe(0, report.GetRawText());
        report.GetProperty("imported").GetInt32().ShouldBe(7);

        var topics = await (await _app.As().GetAsync($"/bcf/3.0/projects/{_project}/topics")).JsonAsync();
        var byTitle = topics.EnumerateArray().ToDictionary(t => t.GetProperty("title").GetString()!, t => t);
        byTitle["Fensterdichtung undicht"].GetProperty("topic_status").GetString().ShouldBe("Angenommen");
        byTitle["Raumklima Großraum zu warm"].GetProperty("topic_status").GetString().ShouldBe("In Bearbeitung");
        byTitle["Tür schließt nicht"].GetProperty("creation_author").GetString().ShouldBe("planer@example.com");

        // T6: linked to the element of the ifc_guid; T7: 223P equipment via authoring_tool_id
        var links = (await _app.OutboxAsync()).Where(m => m.EventType == GraphEventTypes.RelationUpserted && m.Payload.Contains(BcfVocabulary.IsAbout)).ToList();
        links.ShouldContain(m => m.Payload.Contains(TestApp.Door.ToString()));
        links.ShouldContain(m => m.Payload.Contains(TestApp.Window.ToString()));
        links.ShouldContain(m => m.Payload.Contains(TestApp.Space.ToString()));
        links.ShouldContain(m => m.Payload.Contains(TestApp.Equipment.ToString()));

        // accepted on import -> exactly one order for the window topic
        var window = Guid.Parse(byTitle["Fensterdichtung undicht"].GetProperty("guid").GetString()!);
        (await _app.OutboxAsync(window)).Count(m => m.Payload.Contains("IfcTaskMAINTENANCE") && m.EventType == GraphEventTypes.NodeUpserted).ShouldBe(1);

        var comments = await (await _app.As().GetAsync($"/bcf/3.0/projects/{_project}/topics/{window}/comments")).JsonAsync();
        comments.EnumerateArray().ShouldHaveSingleItem().GetProperty("author").GetString().ShouldBe("planer@example.com");
    }

    [Theory]
    [InlineData("reporter")]
    [InlineData("provider")]
    public async Task Only_operators_import_because_the_file_sets_statuses_and_authors(string role)
    {
        var response = await _app.As($"{role}@test", role).PostAsync($"/api/projects/{_project}/bcfxml",
            HttpExtensions.File("issues.bcfzip", Sample("valid-3.0.bcfzip"), "application/octet-stream"));

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        var topics = await (await _app.As().GetAsync($"/bcf/3.0/projects/{_project}/topics")).JsonAsync();
        topics.GetArrayLength().ShouldBe(0);
        (await _app.OutboxAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_archive_that_unpacks_beyond_the_limit_is_rejected_before_it_is_read()
    {
        // 40 MiB of zeros weigh a few KB packed (zip bomb).
        var bomb = Rewrite(Sample("valid-3.0.bcfzip"), zip =>
        {
            using var content = zip.CreateEntry("bomb.bin", CompressionLevel.SmallestSize).Open();
            var chunk = new byte[1 << 20];
            for (var i = 0; i < 40; i++)
                content.Write(chunk);
        });

        var response = await _app.As().PostAsync($"/api/projects/{_project}/bcfxml", HttpExtensions.File("issues.bcfzip", bomb, "application/octet-stream"));

        response.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge, await response.Content.ReadAsStringAsync());
        (await (await _app.As().GetAsync($"/bcf/3.0/projects/{_project}/topics")).JsonAsync()).GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task External_entities_of_a_markup_are_not_resolved()
    {
        var secret = Path.Combine(Path.GetTempPath(), $"bcf-xxe-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(secret, "XXE-SECRET");
        try
        {
            var archive = Rewrite(Sample("valid-3.0.bcfzip"), markup: xml => xml
                .Replace("<Markup", $"<!DOCTYPE Markup [<!ENTITY xxe SYSTEM \"{new Uri(secret).AbsoluteUri}\">]><Markup")
                .Replace("<Title>Tür schließt nicht</Title>", "<Title>&xxe;</Title>"));

            var report = await ImportAsync(archive);

            // The entity stays empty: that topic has no title, the others are imported.
            report.GetProperty("imported").GetInt32().ShouldBe(6, report.GetRawText());
            var topics = await (await _app.As().GetAsync($"/bcf/3.0/projects/{_project}/topics")).JsonAsync();
            topics.GetRawText().ShouldNotContain("XXE-SECRET");
        }
        finally
        {
            File.Delete(secret);
        }
    }

    /// <summary>A copy of <paramref name="archive"/>: each markup.bcf through <paramref name="markup"/>, then <paramref name="add"/>.</summary>
    private static byte[] Rewrite(byte[] archive, Action<ZipArchive>? add = null, Func<string, string>? markup = null)
    {
        var copy = new MemoryStream();
        using (var source = new ZipArchive(new MemoryStream(archive)))
        using (var target = new ZipArchive(copy, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in source.Entries)
            {
                using var from = entry.Open();
                using var to = target.CreateEntry(entry.FullName).Open();
                if (markup is null || entry.Name != "markup.bcf")
                {
                    from.CopyTo(to);
                    continue;
                }

                using var reader = new StreamReader(from);
                using var writer = new StreamWriter(to);
                writer.Write(markup(reader.ReadToEnd()));
            }

            add?.Invoke(target);
        }

        return copy.ToArray();
    }

    [Fact]
    public async Task Importing_the_same_file_twice_skips_existing_topics()
    {
        await ImportAsync(Sample("valid-3.0.bcfzip"));
        var second = await ImportAsync(Sample("valid-3.0.bcfzip"));
        second.GetProperty("skipped").GetInt32().ShouldBe(7);
        second.GetProperty("imported").GetInt32().ShouldBe(0);
    }

    [Theory]
    [InlineData("invalid-unknown-type.bcfzip", "Clash")]
    [InlineData("invalid-unknown-status.bcfzip", "Active")]
    [InlineData("invalid-unknown-label.bcfzip", "Architecture")]
    [InlineData("invalid-done-without-proof.bcfzip", "proof")]
    public async Task Invalid_samples_are_rejected_with_the_reason_and_leave_nothing_behind(string file, string reason)
    {
        var report = await ImportAsync(Sample(file));
        report.GetProperty("rejected").GetInt32().ShouldBe(1);
        report.GetProperty("topics")[0].GetProperty("message").GetString()!.ShouldContain(reason);

        var topics = await (await _app.As().GetAsync($"/bcf/3.0/projects/{_project}/topics")).JsonAsync();
        topics.GetArrayLength().ShouldBe(0);
        (await _app.OutboxAsync()).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("3.0")]
    [InlineData("2.1")]
    public async Task Export_and_import_keep_topics_comments_and_viewpoints(string version)
    {
        await ImportAsync(Sample("valid-3.0.bcfzip"));
        var export = await _app.As().GetAsync($"/api/projects/{_project}/bcfxml?version={version}");
        export.StatusCode.ShouldBe(HttpStatusCode.OK);
        var archive = await export.Content.ReadAsByteArrayAsync();

        using var target = new TestApp();
        var targetProject = await target.ProjectAsync();
        var report = await ImportAsync(archive, target, targetProject);
        report.GetProperty("imported").GetInt32().ShouldBe(7, report.GetRawText());

        var source = await Summary(_app, _project);
        var copy = await Summary(target, targetProject);
        copy.ShouldBe(source);
    }

    [Fact]
    public async Task Exported_markup_and_viewpoints_are_valid_against_the_bcf_xml_3_0_schemas()
    {
        await ImportAsync(Sample("valid-3.0.bcfzip"));
        var archive = await (await _app.As().GetAsync($"/api/projects/{_project}/bcfxml?version=3.0")).Content.ReadAsByteArrayAsync();

        var folder = Path.Combine(JsonSchemaValidator.SpecDirectory, "bcf-xml-3.0-schemas");
        XmlSchemaSet Schema(string xsd)
        {
            var set = new XmlSchemaSet { XmlResolver = new XmlUrlResolver() };
            set.Add(null, Path.Combine(folder, xsd));
            set.Compile();
            return set;
        }

        var markup = Schema("markup.xsd");
        var visinfo = Schema("visinfo.xsd");

        using var zip = new ZipArchive(new MemoryStream(archive));
        var checkedEntries = 0;
        foreach (var entry in zip.Entries.Where(e => e.Name is "markup.bcf" || e.Name.EndsWith(".bcfv")))
        {
            var errors = new List<string>();
            var settings = new XmlReaderSettings { ValidationType = ValidationType.Schema, Schemas = entry.Name == "markup.bcf" ? markup : visinfo };
            settings.ValidationEventHandler += (_, e) => errors.Add($"{entry.FullName}: {e.Message}");
            using var reader = XmlReader.Create(entry.Open(), settings);
            while (reader.Read())
            {
            }

            errors.ShouldBeEmpty();
            checkedEntries++;
        }

        checkedEntries.ShouldBeGreaterThan(7);
    }

    /// <summary>What a roundtrip must keep: title, type, status, labels, comments and viewpoint components per topic guid.</summary>
    private static async Task<string> Summary(TestApp app, string project)
    {
        var client = app.As();
        var topics = await (await client.GetAsync($"/bcf/3.0/projects/{project}/topics")).JsonAsync();
        var lines = new List<string>();
        foreach (var topic in topics.EnumerateArray().OrderBy(t => t.GetProperty("guid").GetString()))
        {
            var guid = topic.GetProperty("guid").GetString();
            var comments = await (await client.GetAsync($"/bcf/3.0/projects/{project}/topics/{guid}/comments")).JsonAsync();
            var viewpoints = await (await client.GetAsync($"/bcf/3.0/projects/{project}/topics/{guid}/viewpoints")).JsonAsync();
            var selections = new List<string>();
            foreach (var viewpoint in viewpoints.EnumerateArray())
            {
                var selection = await (await client.GetAsync($"/bcf/3.0/projects/{project}/topics/{guid}/viewpoints/{viewpoint.GetProperty("guid").GetString()}/selection")).JsonAsync();
                selections.AddRange(selection.GetProperty("selection").EnumerateArray()
                    .Select(c => c.TryGetProperty("ifc_guid", out var g) ? g.GetString()! : c.GetProperty("authoring_tool_id").GetString()!));
            }

            lines.Add(string.Join(" | ", guid, topic.GetProperty("title").GetString(), topic.GetProperty("topic_type").GetString(),
                topic.GetProperty("topic_status").GetString(), string.Join(",", topic.GetProperty("labels").EnumerateArray().Select(l => l.GetString())),
                string.Join(",", comments.EnumerateArray().Select(c => c.GetProperty("guid").GetString() + ":" + c.GetProperty("comment").GetString())),
                string.Join(",", viewpoints.EnumerateArray().Select(v => v.GetProperty("guid").GetString())),
                string.Join(",", selections)));
        }

        return string.Join("\n", lines);
    }
}
