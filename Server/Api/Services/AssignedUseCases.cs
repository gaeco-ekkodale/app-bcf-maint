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
using Gaeco.Graph.Projection;

namespace Gaeco.BcfMaint.Api.Services;

/// <summary>
/// The use cases assigned to bcfMaint in PlatformConfig: those whose state topic the graph projection
/// reads. bcfMaint shows and writes only these; the event router refuses a batch for any other.
/// </summary>
public sealed class AssignedUseCases(IGraphProjectionProgress progress)
{
    /// <summary>Whether <see cref="All"/> is complete.</summary>
    public bool Listed => progress.Current.Listed;

    public IReadOnlyCollection<Guid> All => progress.Current.UseCases;

    public bool Contains(Guid useCase) => progress.Current.UseCases.Contains(useCase);

    /// <summary>Raised after the progress of the graph projection changed; a handler returns at once.</summary>
    public event EventHandler? Changed
    {
        add => progress.Changed += value;
        remove => progress.Changed -= value;
    }

    /// <summary>503 while the assigned use cases are not known yet.</summary>
    public void RequireListed()
    {
        if (!progress.Current.Listed)
            throw BcfException.Unavailable("bcfMaint does not know its assigned use cases yet; try again in a moment.");
    }

    /// <summary>The check before a graph change: 503 while not listed, 409 for a use case not assigned to bcfMaint.</summary>
    public void Require(Guid useCase)
    {
        if (Contains(useCase))
            return;
        RequireListed();
        throw BcfException.Conflict($"The use case {useCase:D} is not assigned to bcfMaint; the change was not saved.");
    }

    /// <summary>Returns once the assigned use cases are known.</summary>
    public async Task WaitListedAsync(CancellationToken cancellationToken)
    {
        if (progress.Current.Listed)
            return;

        var listed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler onChanged = (_, _) =>
        {
            if (progress.Current.Listed)
                listed.TrySetResult();
        };
        progress.Changed += onChanged;
        try
        {
            if (!progress.Current.Listed)
                await listed.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            progress.Changed -= onChanged;
        }
    }
}
