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
using Gaeco.BcfMaint.Api.Bcf;
using Gaeco.BcfMaint.Api.Options;
using Gaeco.BcfMaint.Domain.Bcf;
using Gaeco.Graph.Contracts;
using Microsoft.AspNetCore.Http;

namespace Gaeco.BcfMaint.Api.Tests.Unit;

public sealed class CatalogTests
{
    private readonly BcfCatalog _catalog = BcfCatalog.Load();

    [Fact]
    public void Status_set_and_types_are_those_of_usec_001()
    {
        _catalog.Extensions.TopicStatus.Labels.ShouldBe(["Offen", "Angenommen", "Abgelehnt", "In Bearbeitung", "Durchgeführt", "Zurückgenommen", "Geschlossen"]);
        _catalog.Extensions.TopicType.Labels.ShouldBe(["Störung", "Mangel", "Gewährleistung", "Information"]);
        _catalog.InitialStatus.Code.ShouldBe(StatusCode.Open);
        _catalog.Extensions.TopicType.Items.Single(i => i.Failure).Code.ShouldBe("fault");
        _catalog.Extensions.TopicType.ByCode("information")!.CreatesOrder.ShouldBeFalse();
    }

    [Fact]
    public void Codes_and_labels_are_unique_and_roles_reference_known_statuses()
    {
        foreach (var list in new[] { _catalog.Extensions.TopicType, _catalog.Extensions.TopicStatus, _catalog.Extensions.TopicLabel, _catalog.Extensions.Stage, _catalog.Extensions.Priority })
        {
            list.Items.Select(i => i.Code).ShouldBeUnique();
            list.Items.Select(i => i.Label).ShouldBeUnique();
        }

        _catalog.Roles.Keys.ShouldBe(["operator", "provider", "reporter"], ignoreOrder: true);
        foreach (var role in _catalog.Roles.Values)
            role.Statuses.ShouldAllBe(code => _catalog.Extensions.TopicStatus.ByCode(code) != null);
    }

    [Fact]
    public void Link_class_has_the_properties_of_usec_001_6_2()
    {
        _catalog.Classification.Iri.ShouldBe(BcfVocabulary.TopicReference);
        _catalog.Properties.Select(p => p.Iri).ShouldBe(
            [BcfVocabulary.TopicName, BcfVocabulary.ApiBaseUrl, BcfVocabulary.BcfVersion, BcfVocabulary.ProjectId, BcfVocabulary.TopicGuid, BcfVocabulary.ServerAssignedId],
            ignoreOrder: true);
    }
}

public sealed class TopicWorkflowTests
{
    private readonly TopicWorkflow _workflow = new(BcfCatalog.Load());

    [Theory]
    [InlineData("operator", StatusCode.Open, false, false, StatusCode.Accepted, WorkflowOutcome.Allowed)]
    [InlineData("provider", StatusCode.Open, false, false, StatusCode.Accepted, WorkflowOutcome.Forbidden)]
    [InlineData("provider", StatusCode.Accepted, true, false, StatusCode.InProgress, WorkflowOutcome.Allowed)]
    [InlineData("provider", StatusCode.Open, false, false, StatusCode.InProgress, WorkflowOutcome.Invalid)]
    [InlineData("provider", StatusCode.Accepted, true, false, StatusCode.Done, WorkflowOutcome.Invalid)] // done without proof
    [InlineData("provider", StatusCode.Open, false, true, StatusCode.Done, WorkflowOutcome.Invalid)] // done without acceptance
    [InlineData("provider", StatusCode.InProgress, true, true, StatusCode.Done, WorkflowOutcome.Allowed)]
    [InlineData("operator", StatusCode.Done, true, true, StatusCode.Closed, WorkflowOutcome.Allowed)]
    [InlineData("operator", StatusCode.Done, true, true, StatusCode.Withdrawn, WorkflowOutcome.Invalid)]
    [InlineData("operator", StatusCode.Closed, true, true, StatusCode.Accepted, WorkflowOutcome.Invalid)]
    [InlineData("operator", StatusCode.Accepted, true, false, StatusCode.Withdrawn, WorkflowOutcome.Allowed)]
    [InlineData("reporter", StatusCode.Open, false, false, StatusCode.Withdrawn, WorkflowOutcome.Forbidden)]
    [InlineData("operator", StatusCode.Open, false, false, "nonsense", WorkflowOutcome.Invalid)]
    public void Status_rules(string role, string from, bool accepted, bool proof, string to, WorkflowOutcome expected) =>
        _workflow.Decide(role, new TopicState(from, accepted, proof), to).Outcome.ShouldBe(expected);

    [Fact]
    public void Import_checks_the_rules_but_not_the_role() =>
        _workflow.Decide("reporter", new TopicState(StatusCode.Open, false, false), StatusCode.Accepted, checkRole: false).IsAllowed.ShouldBeTrue();

    [Fact]
    public void Allowed_statuses_for_includeAuthorization() =>
        _workflow.AllowedStatusCodes("operator", new TopicState(StatusCode.Open, false, false))
            .ShouldBe([StatusCode.Open, StatusCode.Accepted, StatusCode.Rejected, StatusCode.Withdrawn, StatusCode.Closed]);
}

public sealed class MaintenanceGraphPlannerTests
{
    private static readonly Guid Topic = Guid.Parse("a1b2c3d4-0001-4a00-8000-000000000001");
    private static readonly GraphTarget Door = new(Guid.Parse("33333333-3333-4333-8333-333333333333"), "https://identifier.buildingsmart.org/uri/buildingsmart/ifc/4.3/class/IfcDoor");
    private static readonly TopicLink Link = new(Topic, Guid.NewGuid(), "BCF-00001", "https://bcf.test/bcf/3.0");
    private readonly MaintenanceGraphPlanner _planner = new(new MaintenanceVocabulary());

    private static string Serialize(IEnumerable<InboxEvent> events) =>
        string.Join('\n', events.Select(e => $"{GraphEventTypes.Of(e)} {GraphJson.Serialize(e)}"));

    [Fact]
    public void Node_ids_are_uuidv5_and_planning_twice_is_identical()
    {
        BcfVocabulary.TopicNodeId(Topic).ShouldBe(BcfVocabulary.TopicNodeId(Topic));
        BcfVocabulary.TopicNodeId(Topic).ToString()[14].ShouldBe('5'); // version nibble
        Serialize(_planner.Accept(Link, Door)).ShouldBe(Serialize(_planner.Accept(Link, Door)));
        Serialize(_planner.Link(Link, Door)).ShouldBe(Serialize(_planner.Link(Link, Door)));
    }

    [Fact]
    public void Link_node_carries_no_status_comment_or_person()
    {
        var node = (NodeUpserted)_planner.Link(Link, Door)[0];
        node.Classification.ShouldBe(BcfVocabulary.TopicReference);
        node.Values!.Keys.ShouldBe([BcfVocabulary.TopicName, BcfVocabulary.ApiBaseUrl, BcfVocabulary.BcfVersion, BcfVocabulary.ProjectId, BcfVocabulary.TopicGuid, BcfVocabulary.ServerAssignedId], ignoreOrder: true);
    }

    [Fact]
    public void Withdrawal_only_updates_statuses()
    {
        var events = _planner.Withdraw(Topic, MaintenanceGraphPlanner.TaskNodeId(Topic), ownsOrder: true);
        events.Count.ShouldBe(2);
        events.ShouldAllBe(e => e is NodeUpserted);
        Serialize(events).ShouldContain("storniert");
        _planner.Withdraw(Topic, task: null, ownsOrder: true).ShouldBeEmpty();
    }

    [Fact]
    public void Done_without_other_open_faults_sets_operating_state()
    {
        var proof = new ProofDocument(Guid.NewGuid(), "p.pdf", "bcfmaint", "k", "application/pdf");
        var events = _planner.Done(Link, Door, MaintenanceGraphPlanner.TaskNodeId(Topic), ownsOrder: true, proof, DateTimeOffset.UtcNow,
            MaintenanceGraphPlanner.StateNodeId(Topic), otherOpenFaults: false);
        Serialize(events).ShouldContain("OperatingState");
        events.Count(e => e is RelationDeleted).ShouldBe(1);

        var kept = _planner.Done(Link, Door, null, ownsOrder: false, proof, DateTimeOffset.UtcNow, MaintenanceGraphPlanner.StateNodeId(Topic), otherOpenFaults: true);
        Serialize(kept).ShouldNotContain("OperatingState");
        Serialize(kept).ShouldNotContain("realizedBy");
    }
}

public sealed class ODataTests
{
    private static readonly IReadOnlySet<string> Fields = new HashSet<string> { "topic_type", "labels", "creation_date", "index", "title" };

    private static readonly IReadOnlyDictionary<string, object?>[] Rows =
    [
        new Dictionary<string, object?> { ["topic_type"] = "Störung", ["labels"] = new List<string> { "420", "430" }, ["creation_date"] = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), ["index"] = 1.0, ["title"] = "Heizung" },
        new Dictionary<string, object?> { ["topic_type"] = "Mangel", ["labels"] = new List<string>(), ["creation_date"] = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero), ["index"] = 2.0, ["title"] = "O'Brien Tür" },
    ];

    private static int Count(string filter) => Rows.Count(OData.Parse(filter, Fields));

    [Theory]
    [InlineData("topic_type eq 'Störung'", 1)]
    [InlineData("topic_type ne 'Störung'", 1)]
    [InlineData("labels/any(l: l eq '430')", 1)]
    [InlineData("labels eq '420'", 1)]
    [InlineData("creation_date gt 2026-03-01T00:00:00Z", 1)]
    [InlineData("creation_date ge 2026-01-01T00:00:00Z and index lt 2", 1)]
    [InlineData("(topic_type eq 'Mangel' or index eq 1) and not contains(title, 'xyz')", 2)]
    [InlineData("title eq 'O''Brien Tür'", 1)]
    [InlineData("startswith(title, 'Hei')", 1)]
    public void Filters(string filter, int expected) => Count(filter).ShouldBe(expected);

    [Theory]
    [InlineData("unknown eq 'x'")]
    [InlineData("topic_type like 'x'")]
    [InlineData("topic_type eq 'unterminated")]
    [InlineData("topic_type eq")]
    public void Malformed_filters_are_400(string filter) =>
        Should.Throw<BcfException>(() => OData.Parse(filter, Fields)).StatusCode.ShouldBe(400);

    [Fact]
    public void Order_top_skip()
    {
        var result = OData.Apply(Rows, r => r, Fields, Fields, null, "creation_date desc", "1", "0", 100);
        result.ShouldHaveSingleItem()["title"].ShouldBe("O'Brien Tür");
    }
}

public sealed class CurrentUserTests
{
    [Theory]
    [InlineData(new[] { "bcf-provider" }, "provider")]
    [InlineData(new[] { "bcf-provider", "bcf-operator" }, "operator")]
    [InlineData(new string[0], "reporter")]
    public void Role_from_token_roles(string[] roles, string expected)
    {
        var user = new CurrentUser(new HttpContextAccessor(), Microsoft.Extensions.Options.Options.Create(new BcfOptions()), Microsoft.Extensions.Options.Options.Create(new KeycloakOptions { ClientId = "app-bcf-maint" }));
        user.ResolveRole(roles.ToHashSet()).ShouldBe(expected);
    }

    [Fact]
    public void Roles_of_the_own_client_and_groups_are_read()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("realm_access", "{\"roles\":[\"bcf-operator\"]}"),
            new Claim("resource_access", "{\"app-bcf-maint\":{\"roles\":[\"bcf-provider\",\"user\"]},\"app-other\":{\"roles\":[\"bcf-operator\"]}}"),
            new Claim("groups", "/bcf-reporter"),
        ], "test"));
        CurrentUser.TokenRoles(principal, "app-bcf-maint").ShouldBe(["bcf-provider", "user", "bcf-reporter"], ignoreOrder: true);
    }
}
