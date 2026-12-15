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
using Gaeco.BcfMaint.Api.Messaging;
using Gaeco.BcfMaint.Domain.Models;
using Gaeco.BcfMaint.Domain.Repositories;
using Gaeco.BcfMaint.Events.IfcFiles;

namespace Gaeco.BcfMaint.Api.Services;

/// <summary>
/// Applies the IFC files (<see cref="IfcFileEvent.Topic"/>) to <c>ifc_file</c>: the file references of
/// files_information (PBI 9994). Upsert by key, delete by key on a tombstone. Files of every use case are
/// kept, so a use case assigned later has its files at once; a project reads those of its use case.
/// </summary>
public class ProjectionService(
    IIfcFileRepository ifcFiles,
    ILogger<ProjectionService> logger)
{
    public async Task ApplyIfcFileAsync(ConsumedMessage message, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(message.Key, out var id))
            return;

        if (message.Value is null)
        {
            await ifcFiles.DeleteAsync(id, cancellationToken);
            logger.LogInformation("IFC upload {File} removed.", id);
            return;
        }

        if (message.Headers.GetValueOrDefault(IfcFileEvent.TypeHeader) != IfcFileEvent.Upserted)
            return;

        IfcFileEvent? file;
        try
        {
            file = IfcFileEvent.Parse(message.Value);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "IFC file at {Partition}@{Offset} skipped: unreadable body.", message.Partition, message.Offset);
            return;
        }

        if (file is null || !Guid.TryParse(file.BuildingNodeId, out var building))
            return;

        if (!Guid.TryParse(file.UseCaseId, out var useCase))
        {
            await ifcFiles.DeleteAsync(id, cancellationToken);
            return;
        }

        await ifcFiles.UpsertAsync(new IfcFile
        {
            Id = id,
            UseCaseId = useCase.ToString("D"),
            BuildingNodeId = building,
            Name = file.Name,
            Trade = file.Trade,
            Bucket = file.Bucket,
            ObjectKey = file.ObjectKey,
            Etag = file.Etag,
            FileNodeId = Guid.TryParse(file.FileNodeId, out var fileNode) ? fileNode : null,
        }, cancellationToken);

        logger.LogInformation("IFC file {File} ({Name}) for building {Building}.", id, file.Name, building);
    }
}
