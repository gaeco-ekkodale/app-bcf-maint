// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.BcfMaint.Api.Bcf;
using Gaeco.BcfMaint.Api.Bcf.Generated;
using Gaeco.BcfMaint.Api.Storage;
using Gaeco.BcfMaint.Domain.Bcf;
using Gaeco.BcfMaint.Domain.Models;
using Gaeco.BcfMaint.Domain.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Gaeco.BcfMaint.Api.Services;

/// <summary>
/// Document services (3.8): the proof documents of done reports (9.5) and any other file of a topic.
/// Binary content in gaeco-s3; the document guid is what a document reference points at.
/// </summary>
public sealed class DocumentService(BcfContext context, IObjectStorage storage)
{
    public async Task<IReadOnlyList<Document_GET>> ListAsync(string version, string projectId, string topicId, CancellationToken cancellationToken)
    {
        var (_, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        var documents = await context.Db.Documents.AsNoTracking()
            .Where(d => d.TopicGuid == topic.Guid)
            .OrderBy(d => d.CreatedAt)
            .ToListAsync(cancellationToken);
        return [.. documents.Select(ToDto)];
    }

    public async Task<Document_GET> UploadAsync(string version, string projectId, string topicId, IFormFile? file, CancellationToken cancellationToken,
        Guid? guid = null)
    {
        var (project, topic) = await context.ProjectAndTopicAsync(version, projectId, topicId, cancellationToken);
        context.RequireProject(BcfActions.CreateDocument);
        if (file is null || file.Length == 0)
            throw BcfException.BadRequest("Send the document as multipart/form-data with one file.");

        await using var content = file.OpenReadStream();
        var document = await StoreAsync(project, topic, content, file.FileName, file.ContentType, guid, cancellationToken);
        await context.Db.SaveChangesAsync(cancellationToken);
        return ToDto(document);
    }

    /// <summary>Stores the binary and stages the document row (shared with the BCF-XML import).</summary>
    public async Task<BcfDocument> StoreAsync(BcfProject project, BcfTopic topic, Stream content, string? fileName, string? contentType,
        Guid? guid, CancellationToken cancellationToken)
    {
        var id = guid ?? Guid.NewGuid();
        if (await context.Db.Documents.AnyAsync(d => d.Guid == id, cancellationToken))
            throw BcfException.Conflict($"A document with guid '{id}' already exists.");

        var name = Path.GetFileName(string.IsNullOrWhiteSpace(fileName) ? "document" : fileName);
        var type = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType;
        var stored = await storage.PutAsync(ObjectKeys.Document(project.Id, id), content, type, cancellationToken);
        var document = new BcfDocument
        {
            Guid = id,
            ProjectId = project.Id,
            TopicGuid = topic.Guid,
            Filename = name,
            ContentType = type,
            Size = stored.Size,
            Bucket = stored.Bucket,
            ObjectKey = stored.ObjectKey,
            CreatedAt = context.Now,
            CreatedBy = context.User.Id,
        };
        context.Db.Documents.Add(document);
        return document;
    }

    public async Task<(Stream Content, string FileName)> DownloadAsync(string version, string projectId, string documentId,
        CancellationToken cancellationToken)
    {
        BcfContext.CheckVersion(version);
        var project = await context.ProjectAsync(projectId, cancellationToken);
        var id = BcfContext.ParseGuid(documentId, "Document");
        var document = await context.Db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Guid == id && d.ProjectId == project.Id, cancellationToken)
                       ?? throw BcfException.NotFound($"Document '{documentId}' not found.");
        var (content, _) = await storage.GetAsync(document.ObjectKey, cancellationToken)
                           ?? throw BcfException.NotFound("The document file is missing.");
        return (content, document.Filename);
    }

    /// <summary>A presigned download URL for the MFE (UC-11 pattern).</summary>
    public async Task<PresignedUrl> PresignAsync(string projectId, string documentId, CancellationToken cancellationToken)
    {
        var project = await context.ProjectAsync(projectId, cancellationToken);
        var id = BcfContext.ParseGuid(documentId, "Document");
        var document = await context.Db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Guid == id && d.ProjectId == project.Id, cancellationToken)
                       ?? throw BcfException.NotFound($"Document '{documentId}' not found.");
        return await storage.PresignGetAsync(document.ObjectKey, document.Filename);
    }

    private static Document_GET ToDto(BcfDocument document) => new()
    {
        Guid = document.Guid.ToString("D"),
        Filename = document.Filename,
    };
}

/// <summary>
/// files_information (3.3.1, PBI 9991): the IFC models of the building in the project's use case from the viewer-neutral file
/// references of the IFC importer (<c>mont:IfcFileResource</c>, UC-11). ifc_project is the GlobalId of
/// the IfcProject the file reference is about.
/// </summary>
public sealed class FilesInformationService(BcfContext context, IIfcFileRepository files, IProjectionRepository projection)
{
    private const string IfcFileResource = BcfVocabulary.MontNamespace + "IfcFileResource";

    public async Task<IReadOnlyList<Project_file_information>> GetAsync(string version, string projectId, CancellationToken cancellationToken)
    {
        BcfContext.CheckVersion(version);
        var project = await context.ProjectAsync(projectId, cancellationToken);
        var result = new List<Project_file_information>();
        foreach (var file in await files.GetByBuildingAsync(project.UseCaseId, project.BuildingNodeId, cancellationToken))
        {
            var ifcProject = await IfcProjectGlobalIdAsync(project.UseCaseId, file, cancellationToken);
            result.Add(new Project_file_information
            {
                Display_information =
                [
                    new Project_file_display_information { Field_display_name = "Modell", Field_value = file.Name },
                    new Project_file_display_information { Field_display_name = "Gewerk", Field_value = file.Trade },
                    new Project_file_display_information { Field_display_name = "Stand", Field_value = BcfContext.Format(file.UpdatedAt) },
                ],
                File = new File_GET
                {
                    Ifc_project = ifcProject,
                    Filename = file.Name,
                    Date = BcfContext.Format(file.UpdatedAt),
                    Reference = file.FileNodeId?.ToString("D") ?? file.Id.ToString("D"),
                },
            });
        }

        return result;
    }

    private async Task<string?> IfcProjectGlobalIdAsync(Guid useCase, IfcFile file, CancellationToken cancellationToken)
    {
        if (file.FileNodeId is not { } node)
            return null;
        var about = await projection.GetEdgesAsync(useCase, BcfVocabulary.IsAbout, subjectId: node, subjectClassification: IfcFileResource,
            cancellationToken: cancellationToken);
        var targets = await projection.GetNodesAsync(useCase, about.Select(e => e.ObjectId), cancellationToken);
        return targets.Select(t => t.IfcGlobalId).FirstOrDefault(g => g is not null);
    }
}
