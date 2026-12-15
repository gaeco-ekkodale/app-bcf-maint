// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace Gaeco.BcfMaint.Api.Bcf;

/// <summary>An expected failure of a BCF or Foundation call, answered in the Foundation error format.</summary>
public sealed class BcfException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;

    public static BcfException BadRequest(string message) => new(StatusCodes.Status400BadRequest, message);

    public static BcfException Forbidden(string message) => new(StatusCodes.Status403Forbidden, message);

    public static BcfException NotFound(string message) => new(StatusCodes.Status404NotFound, message);

    public static BcfException Conflict(string message) => new(StatusCodes.Status409Conflict, message);

    public static BcfException Unavailable(string message) => new(StatusCodes.Status503ServiceUnavailable, message);

    /// <summary>409: the topic or project changed after it was read (optimistic concurrency); nothing of the request was saved.</summary>
    public static BcfException ChangedConcurrently() => Conflict("The topic or project was changed concurrently; read it again and retry.");

    public static BcfException UnsupportedVersion(string version) =>
        new(StatusCodes.Status404NotFound, $"API version '{version}' is not supported; see GET /foundation/versions.");
}

/// <summary>The Foundation error body (<c>error.json</c>): <c>{ "message": "..." }</c>.</summary>
public sealed record FoundationError(string Message);

/// <summary>Turns <see cref="BcfException"/> and model binding failures into the Foundation error format.</summary>
public sealed class BcfErrorFilter : IExceptionFilter, IAlwaysRunResultFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is BcfException bcf)
        {
            context.Result = Error(bcf.StatusCode, bcf.Message);
            context.ExceptionHandled = true;
        }
        else if (context.Exception is JsonException json)
        {
            context.Result = Error(StatusCodes.Status400BadRequest, $"Invalid JSON: {json.Message}");
            context.ExceptionHandled = true;
        }
        else if (context.Exception is DbUpdateConcurrencyException)
        {
            var conflict = BcfException.ChangedConcurrently();
            context.Result = Error(conflict.StatusCode, conflict.Message);
            context.ExceptionHandled = true;
        }
    }

    public void OnResultExecuting(ResultExecutingContext context)
    {
        // ProblemDetails of the framework (model binding, 404 of NotFound()) in the Foundation format.
        if (context.Result is ObjectResult { Value: ProblemDetails problem } result)
            context.Result = Error(result.StatusCode ?? problem.Status ?? 400, Describe(problem));
        else if (context.Result is StatusCodeResult { StatusCode: >= 400 } status)
            context.Result = Error(status.StatusCode, ReasonPhrase(status.StatusCode));
    }

    public void OnResultExecuted(ResultExecutedContext context)
    {
    }

    public static ObjectResult Error(int statusCode, string message) =>
        new(new FoundationError(message)) { StatusCode = statusCode };

    private static string Describe(ProblemDetails problem)
    {
        if (problem is ValidationProblemDetails validation && validation.Errors.Count > 0)
            return string.Join(" ", validation.Errors.SelectMany(e => e.Value.Select(m => string.IsNullOrEmpty(e.Key) ? m : $"{e.Key}: {m}")));
        return problem.Detail ?? problem.Title ?? "Request failed.";
    }

    private static string ReasonPhrase(int status) =>
        Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(status) is { Length: > 0 } phrase ? phrase : $"HTTP {status}";
}
