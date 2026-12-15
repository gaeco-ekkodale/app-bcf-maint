// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.BcfMaint.Domain.Models;
using Gaeco.BcfMaint.Domain.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Gaeco.BcfMaint.Infrastructure.Repositories;

public class CheckpointRepository(BcfMaintDbContext db, TimeProvider clock) : ICheckpointRepository
{
    public async Task<IReadOnlyDictionary<(string Topic, int Partition), long>> LoadAsync(
        string consumerGroup, CancellationToken cancellationToken = default)
    {
        var rows = await db.ConsumerCheckpoints.AsNoTracking()
            .Where(c => c.ConsumerGroup == consumerGroup)
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(c => (c.Topic, c.Partition), c => c.NextOffset);
    }

    public async Task SaveAsync(string consumerGroup, string topic, int partition, long nextOffset,
        CancellationToken cancellationToken = default)
    {
        var stored = await db.ConsumerCheckpoints.FindAsync([consumerGroup, topic, partition], cancellationToken);
        if (stored is null)
        {
            stored = new ConsumerCheckpoint { ConsumerGroup = consumerGroup, Topic = topic, Partition = partition };
            db.ConsumerCheckpoints.Add(stored);
        }

        stored.NextOffset = nextOffset;
        stored.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
    }
}

public class IfcFileRepository(BcfMaintDbContext db, TimeProvider clock) : IIfcFileRepository
{
    public async Task UpsertAsync(IfcFile file, CancellationToken cancellationToken = default)
    {
        var stored = await db.IfcFiles.FindAsync([file.Id], cancellationToken);
        if (stored is null)
        {
            stored = new IfcFile { Id = file.Id };
            db.IfcFiles.Add(stored);
        }

        stored.UseCaseId = file.UseCaseId;
        stored.BuildingNodeId = file.BuildingNodeId;
        stored.Name = file.Name;
        stored.Trade = file.Trade;
        stored.Bucket = file.Bucket;
        stored.ObjectKey = file.ObjectKey;
        stored.FileNodeId = file.FileNodeId;
        stored.Etag = file.Etag;
        stored.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
        await db.IfcFiles.Where(f => f.Id == id).ExecuteDeleteAsync(cancellationToken);

    public async Task<IReadOnlyList<IfcFile>> GetAllAsync(CancellationToken cancellationToken = default) =>
        await db.IfcFiles.AsNoTracking().ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<IfcFile>> GetByBuildingAsync(Guid useCase, Guid buildingNodeId, CancellationToken cancellationToken = default)
    {
        var id = useCase.ToString("D");
        return await db.IfcFiles.AsNoTracking()
            .Where(f => f.UseCaseId == id && f.BuildingNodeId == buildingNodeId)
            .OrderBy(f => f.Name)
            .ToListAsync(cancellationToken);
    }
}
