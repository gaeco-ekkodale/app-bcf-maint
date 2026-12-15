// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.BcfMaint.Api.Bcf.Generated;
using Gaeco.BcfMaint.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Gaeco.BcfMaint.Api.Bcf.Controllers;

/// <summary>
/// BCF API 3.0 (BR-15): implements every operation of the generated <see cref="BcfControllerBase"/>
/// (spec/bcf-api-3.0.openapi.json). POST answers 201 (Foundation 1.5); errors use the Foundation format.
/// </summary>
[Authorize]
[ServiceFilter(typeof(BcfErrorFilter))]
public sealed class BcfController(
    ProjectService projects,
    TopicService topics,
    CommentService comments,
    ViewpointService viewpoints,
    DocumentService documents,
    FilesInformationService filesInformation,
    EventService events) : BcfControllerBase
{
    /// <summary>The type of the uploaded files the API hands out (BIM snippets, documents), as the OpenAPI specifies it.</summary>
    private const string BinaryContentType = "application/octet-stream";

    private bool IncludeAuthorization =>
        Request.Query.TryGetValue("includeAuthorization", out var value) && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    // ----- Projects (3.1) -----

    public override async Task<ActionResult<ICollection<Project_GET>>> ProjectsAll(string version)
    {
        BcfContext.CheckVersion(version);
        return Ok(await projects.ListAsync(IncludeAuthorization, useCase: null, HttpContext.RequestAborted));
    }

    public override async Task<ActionResult<Project_GET>> ProjectsGET(string version, string project_id)
    {
        BcfContext.CheckVersion(version);
        return await projects.GetAsync(project_id, IncludeAuthorization, HttpContext.RequestAborted);
    }

    public override async Task<ActionResult<Project_GET>> ProjectsPUT(Project_PUT body, string version, string project_id)
    {
        BcfContext.CheckVersion(version);
        return await projects.UpdateAsync(project_id, body, HttpContext.RequestAborted);
    }

    public override async Task<ActionResult<Extensions_GET>> Extensions(string version, string project_id)
    {
        BcfContext.CheckVersion(version);
        return await projects.ExtensionsAsync(project_id, HttpContext.RequestAborted);
    }

    // ----- Topics (3.2) -----

    public override async Task<ActionResult<ICollection<Topic_GET>>> TopicsAll(string version, string project_id, string filter = null!,
        string orderby = null!, string top = null!, string skip = null!) =>
        Ok(await topics.ListAsync(version, project_id, filter, orderby, top, skip, IncludeAuthorization, HttpContext.RequestAborted));

    public override async Task<ActionResult<Topic_GET>> TopicsPOST(Topic_POST body, string version, string project_id) =>
        Created((string?)null, await topics.CreateAsync(version, project_id, body, HttpContext.RequestAborted));

    public override async Task<ActionResult<Topic_GET>> TopicsGET(string version, string project_id, string topic_id) =>
        await topics.GetAsync(version, project_id, topic_id, IncludeAuthorization, HttpContext.RequestAborted);

    public override async Task<ActionResult<Topic_GET>> TopicsPUT(Topic_PUT body, string version, string project_id, string topic_id) =>
        await topics.UpdateAsync(version, project_id, topic_id, body, HttpContext.RequestAborted);

    public override async Task<IActionResult> TopicsDELETE(string version, string project_id, string topic_id)
    {
        await topics.DeleteAsync(version, project_id, topic_id, HttpContext.RequestAborted);
        return Ok();
    }

    /// <summary>A download of the binary file (3.2.6): the uploader's content type is not repeated.</summary>
    public override async Task<IActionResult> SnippetGET(string version, string project_id, string topic_id)
    {
        var content = await topics.GetSnippetAsync(version, project_id, topic_id, HttpContext.RequestAborted);
        return File(content, BinaryContentType, "bim-snippet");
    }

    /// <summary>The snippet arrives as the raw body (application/octet-stream) or as a multipart file.</summary>
    public override async Task<IActionResult> SnippetPUT(IFormFile body, string version, string project_id, string topic_id)
    {
        var (content, contentType) = await BodyAsync(body);
        await using (content)
            await topics.PutSnippetAsync(version, project_id, topic_id, content, contentType, HttpContext.RequestAborted);
        return Ok();
    }

    // ----- Files (3.3) -----

    public override async Task<ActionResult<ICollection<Project_file_information>>> Files_information(string version, string project_id) =>
        Ok(await filesInformation.GetAsync(version, project_id, HttpContext.RequestAborted));

    public override async Task<ActionResult<ICollection<File_GET>>> FilesGET(string version, string project_id, string topic_id) =>
        Ok(await topics.GetFilesAsync(version, project_id, topic_id, HttpContext.RequestAborted));

    public override async Task<ActionResult<ICollection<File_GET>>> FilesPUT(IEnumerable<File_PUT> body, string version, string project_id, string topic_id) =>
        Ok(await topics.PutFilesAsync(version, project_id, topic_id, body, HttpContext.RequestAborted));

    // ----- Comments (3.4) -----

    public override async Task<ActionResult<ICollection<Comment_GET>>> CommentsAll(string version, string project_id, string topic_id,
        string filter = null!, string orderby = null!) =>
        Ok(await comments.ListAsync(version, project_id, topic_id, filter, orderby, IncludeAuthorization, HttpContext.RequestAborted));

    public override async Task<ActionResult<Comment_GET>> CommentsPOST(Comment_POST body, string version, string project_id, string topic_id) =>
        Created((string?)null, await comments.CreateAsync(version, project_id, topic_id, body, HttpContext.RequestAborted));

    public override async Task<ActionResult<Comment_GET>> CommentsGET(string version, string project_id, string topic_id, string comment_id) =>
        await comments.GetAsync(version, project_id, topic_id, comment_id, IncludeAuthorization, HttpContext.RequestAborted);

    public override async Task<ActionResult<Comment_GET>> CommentsPUT(Comment_PUT body, string version, string project_id, string topic_id, string comment_id) =>
        await comments.UpdateAsync(version, project_id, topic_id, comment_id, body, HttpContext.RequestAborted);

    public override async Task<IActionResult> CommentsDELETE(string version, string project_id, string topic_id, string comment_id)
    {
        await comments.DeleteAsync(version, project_id, topic_id, comment_id, HttpContext.RequestAborted);
        return Ok();
    }

    // ----- Viewpoints (3.5) -----

    public override async Task<ActionResult<ICollection<Viewpoint_GET>>> ViewpointsAll(string version, string project_id, string topic_id) =>
        Ok(await viewpoints.ListAsync(version, project_id, topic_id, IncludeAuthorization, HttpContext.RequestAborted));

    public override async Task<ActionResult<Viewpoint_GET>> ViewpointsPOST(Viewpoint_POST body, string version, string project_id, string topic_id) =>
        Created((string?)null, await viewpoints.CreateAsync(version, project_id, topic_id, body, HttpContext.RequestAborted));

    public override async Task<ActionResult<Viewpoint_GET>> ViewpointsGET(string version, string project_id, string topic_id, string viewpoint_id) =>
        await viewpoints.GetAsync(version, project_id, topic_id, viewpoint_id, IncludeAuthorization, HttpContext.RequestAborted);

    public override async Task<IActionResult> ViewpointsDELETE(string version, string project_id, string topic_id, string viewpoint_id)
    {
        await viewpoints.DeleteAsync(version, project_id, topic_id, viewpoint_id, HttpContext.RequestAborted);
        return Ok();
    }

    public override async Task<IActionResult> Snapshot(string version, string project_id, string topic_id, string viewpoint_id)
    {
        var (content, contentType) = await viewpoints.SnapshotAsync(version, project_id, topic_id, viewpoint_id, HttpContext.RequestAborted);
        return File(content, contentType);
    }

    public override async Task<IActionResult> Bitmaps(string version, string project_id, string topic_id, string viewpoint_id, string bitmap_id)
    {
        var (content, contentType) = await viewpoints.BitmapAsync(version, project_id, topic_id, viewpoint_id, bitmap_id, HttpContext.RequestAborted);
        return File(content, contentType);
    }

    public override async Task<ActionResult<Selection_GET>> Selection(string version, string project_id, string topic_id, string viewpoint_id) =>
        new Selection_GET { Selection = (await viewpoints.ComponentsAsync(version, project_id, topic_id, viewpoint_id, HttpContext.RequestAborted)).Selection ?? [] };

    public override async Task<ActionResult<Coloring_GET>> Coloring(string version, string project_id, string topic_id, string viewpoint_id) =>
        new Coloring_GET { Coloring = (await viewpoints.ComponentsAsync(version, project_id, topic_id, viewpoint_id, HttpContext.RequestAborted)).Coloring ?? [] };

    public override async Task<ActionResult<Visibility_GET>> Visibility(string version, string project_id, string topic_id, string viewpoint_id) =>
        new Visibility_GET
        {
            Visibility = (await viewpoints.ComponentsAsync(version, project_id, topic_id, viewpoint_id, HttpContext.RequestAborted)).Visibility
                         ?? new Visibility { Default_visibility = true },
        };

    // ----- Related topics (3.6) -----

    public override async Task<ActionResult<ICollection<Related_topic_GET>>> Related_topicsGET(string version, string project_id, string topic_id) =>
        Ok(await topics.GetRelatedAsync(version, project_id, topic_id, HttpContext.RequestAborted));

    public override async Task<ActionResult<ICollection<Related_topic_GET>>> Related_topicsPUT(IEnumerable<Related_topic_PUT> body, string version,
        string project_id, string topic_id) =>
        Ok(await topics.PutRelatedAsync(version, project_id, topic_id, body, HttpContext.RequestAborted));

    // ----- Document references (3.7) -----

    public override async Task<ActionResult<ICollection<Document_reference_GET>>> Document_referencesAll(string version, string project_id, string topic_id) =>
        Ok(await topics.GetDocumentReferencesAsync(version, project_id, topic_id, HttpContext.RequestAborted));

    public override async Task<ActionResult<Document_reference_GET>> Document_referencesPOST(Document_reference_POST body, string version,
        string project_id, string topic_id) =>
        Created((string?)null, await topics.AddDocumentReferenceAsync(version, project_id, topic_id, body, HttpContext.RequestAborted));

    public override async Task<ActionResult<Document_reference_GET>> Document_referencesPUT(Document_reference_PUT body, string version,
        string project_id, string topic_id, string document_reference_id) =>
        await topics.UpdateDocumentReferenceAsync(version, project_id, topic_id, document_reference_id, body, HttpContext.RequestAborted);

    // ----- Documents (3.8) -----

    public override async Task<ActionResult<ICollection<Document_GET>>> DocumentsAll(string version, string project_id, string topic_id) =>
        Ok(await documents.ListAsync(version, project_id, topic_id, HttpContext.RequestAborted));

    public override async Task<ActionResult<Document_GET>> DocumentsPOST(IFormFile body, string version, string project_id, string topic_id)
    {
        var file = body ?? (Request.HasFormContentType ? Request.Form.Files.FirstOrDefault() : null);
        return Created((string?)null, await documents.UploadAsync(version, project_id, topic_id, file, HttpContext.RequestAborted));
    }

    /// <summary>A download under the document's file name (3.8.3): the uploader's content type is not repeated.</summary>
    public override async Task<IActionResult> DocumentsGET(string version, string project_id, string document_id)
    {
        var (content, fileName) = await documents.DownloadAsync(version, project_id, document_id, HttpContext.RequestAborted);
        return File(content, BinaryContentType, fileName);
    }

    // ----- Events (3.9) -----

    public override async Task<ActionResult<ICollection<Topic_event_GET>>> Events(string version, string project_id, string filter = null!,
        string orderby = null!, string top = null!, string skip = null!) =>
        Ok(await events.TopicEventsAsync(version, project_id, null, filter, orderby, top, skip, HttpContext.RequestAborted));

    public override async Task<ActionResult<ICollection<Topic_event_GET>>> Events2(string version, string project_id, string topic_id,
        string filter = null!, string orderby = null!, string top = null!, string skip = null!) =>
        Ok(await events.TopicEventsAsync(version, project_id, topic_id, filter, orderby, top, skip, HttpContext.RequestAborted));

    public override async Task<ActionResult<ICollection<Comment_event_GET>>> Events3(string version, string project_id, string filter = null!,
        string orderby = null!, string top = null!, string skip = null!) =>
        Ok(await events.CommentEventsAsync(version, project_id, null, null, filter, orderby, top, skip, HttpContext.RequestAborted));

    public override async Task<ActionResult<ICollection<Comment_event_GET>>> Events4(string version, string project_id, string topic_id,
        string comment_id, string filter = null!, string orderby = null!, string top = null!, string skip = null!) =>
        Ok(await events.CommentEventsAsync(version, project_id, topic_id, comment_id, filter, orderby, top, skip, HttpContext.RequestAborted));

    private async Task<(Stream Content, string? ContentType)> BodyAsync(IFormFile? form)
    {
        if (form is not null)
            return (form.OpenReadStream(), form.ContentType);
        if (Request.HasFormContentType && Request.Form.Files.FirstOrDefault() is { } file)
            return (file.OpenReadStream(), file.ContentType);

        var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, HttpContext.RequestAborted);
        if (buffer.Length == 0)
            throw BcfException.BadRequest("The request body is empty.");
        buffer.Position = 0;
        return (buffer, Request.ContentType);
    }
}
