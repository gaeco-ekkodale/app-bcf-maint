// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

namespace Gaeco.BcfMaint.Api.Hubs;

using Gaeco.BcfMaint.Api.Services;
using Microsoft.AspNetCore.SignalR;

/// <summary>
/// Tells the clients how far the service is with the graph it reads and the graph changes it sends,
/// so that they can show that data is still arriving or going out.
/// </summary>
/// <remarks>
/// Unauthenticated, like the progress hubs of the other gaeco services: a browser cannot put headers on a
/// web socket handshake, and the messages carry nothing but counts and IDs. Names come from the
/// authenticated API.
/// </remarks>
public sealed class ProgressHub(ConsumptionProgress progress) : Hub
{
    /// <summary>Client method invoked with the <see cref="ConsumptionProgressDto"/> of every stream.</summary>
    public const string ProgressChangedEvent = "ProgressChanged";

    /// <summary>Sends the current state to a new client, which otherwise waits for the next change.</summary>
    public override async Task OnConnectedAsync()
    {
        await Clients.Caller.SendAsync(ProgressChangedEvent, progress.Snapshot());
        await base.OnConnectedAsync();
    }
}
