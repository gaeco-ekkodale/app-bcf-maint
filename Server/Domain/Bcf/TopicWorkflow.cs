// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

namespace Gaeco.BcfMaint.Domain.Bcf;

/// <summary>Status codes of the status set (USEC-001 2.8); the labels come from the catalog.</summary>
public static class StatusCode
{
    public const string Open = "open";
    public const string Accepted = "accepted";
    public const string Rejected = "rejected";
    public const string InProgress = "in_progress";
    public const string Done = "done";
    public const string Withdrawn = "withdrawn";
    public const string Closed = "closed";
}

public enum WorkflowOutcome
{
    Allowed,

    /// <summary>400: a value outside the extensions, or a rule of the status set (E2, E5, A7).</summary>
    Invalid,

    /// <summary>403: the role may not set this status (per-entity authorization).</summary>
    Forbidden,
}

public sealed record WorkflowDecision(WorkflowOutcome Outcome, string? Message = null)
{
    public static readonly WorkflowDecision Allowed = new(WorkflowOutcome.Allowed);

    public bool IsAllowed => Outcome == WorkflowOutcome.Allowed;

    public static WorkflowDecision Invalid(string message) => new(WorkflowOutcome.Invalid, message);

    public static WorkflowDecision Forbidden(string message) => new(WorkflowOutcome.Forbidden, message);
}

/// <summary>The state of a topic the status rules look at.</summary>
public sealed record TopicState(string? StatusCode, bool Accepted, bool HasProofDocument);

/// <summary>
/// The rules of the status set (USEC-001 2.8, BR-06, BR-08, E2, E5, A7) and the role model of the
/// per-entity authorization (3). Pure, so the API, the BCF-XML import and the MFE share one truth.
/// </summary>
public sealed class TopicWorkflow(BcfCatalog catalog)
{
    /// <summary>Statuses no change leads out of, except closing.</summary>
    private static readonly HashSet<string> Final = [StatusCode.Done, StatusCode.Withdrawn, StatusCode.Rejected];

    public BcfCatalog Catalog => catalog;

    /// <summary>The status codes a role may set on a topic in the given state (for includeAuthorization).</summary>
    public IReadOnlyList<string> AllowedStatusCodes(string role, TopicState state) =>
        [.. catalog.Extensions.TopicStatus.Items
            .Select(i => i.Code)
            .Where(code => code == state.StatusCode || Decide(role, state, code).IsAllowed)];

    /// <summary>Checks a status change. An unchanged status is always allowed.</summary>
    /// <param name="checkRole">False for the BCF-XML import: the file carries statuses set by other people; only the rules apply.</param>
    public WorkflowDecision Decide(string role, TopicState current, string targetCode, bool checkRole = true)
    {
        if (catalog.Extensions.TopicStatus.ByCode(targetCode) is null)
            return WorkflowDecision.Invalid($"Status '{targetCode}' is not in the project extensions.");

        if (current.StatusCode == targetCode)
            return WorkflowDecision.Allowed;

        if (checkRole && (!catalog.Roles.TryGetValue(role, out var permissions) || !permissions.Statuses.Contains(targetCode)))
            return WorkflowDecision.Forbidden($"The role '{role}' may not set the status '{Label(targetCode)}'.");

        if (current.StatusCode == StatusCode.Closed)
            return WorkflowDecision.Invalid($"The topic is {Label(StatusCode.Closed)}.");

        if (current.StatusCode is not null && Final.Contains(current.StatusCode) && targetCode != StatusCode.Closed)
            return WorkflowDecision.Invalid($"A topic in status '{Label(current.StatusCode)}' can only be closed.");

        return targetCode switch
        {
            StatusCode.Accepted when current.StatusCode is not (StatusCode.Open or null) =>
                WorkflowDecision.Invalid($"Only an open request can be accepted (current: '{Label(current.StatusCode)}')."),
            StatusCode.Rejected when current.StatusCode is not (StatusCode.Open or null) =>
                WorkflowDecision.Invalid($"Only an open request can be rejected (current: '{Label(current.StatusCode)}')."),
            StatusCode.InProgress when !current.Accepted =>
                WorkflowDecision.Invalid($"'{Label(StatusCode.InProgress)}' requires an accepted request."),
            StatusCode.Done when !current.Accepted =>
                WorkflowDecision.Invalid($"'{Label(StatusCode.Done)}' requires a prior '{Label(StatusCode.Accepted)}' (BR-08, E5)."),
            StatusCode.Done when !current.HasProofDocument =>
                WorkflowDecision.Invalid($"'{Label(StatusCode.Done)}' requires a proof document of this topic: upload it to this topic (POST documents) "
                                         + "and reference it by document_guid; a document of another topic is no proof (BR-08, A7)."),
            _ => WorkflowDecision.Allowed,
        };
    }

    /// <summary>Checks a value against one extension list (E2). Null passes (the field is optional).</summary>
    public static string? CheckValue(CatalogList list, string field, string? value) =>
        value is null || list.Find(value) is not null
            ? null
            : $"'{value}' is not an allowed {field} (project extensions: {string.Join(", ", list.Labels)}).";

    private string Label(string? code) => catalog.Extensions.TopicStatus.ByCode(code)?.Label ?? code ?? "-";
}
