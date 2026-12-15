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

/// <summary>
/// How far the service is with one stream of events, as sent over the progress hub.
/// </summary>
/// <param name="Source">The stream: <c>graph</c> (the state topics of the assigned use cases, read) or <c>requests</c> (graph changes of BCF topics, sent).</param>
/// <param name="Pending">Events not applied or not sent yet; 0 when caught up.</param>
/// <param name="Applied">
/// For <c>requests</c>, the changes sent in the current round, or in the last one once idle. For
/// <c>graph</c>, the read position saved with the data: it changes whenever the projection applied something.
/// </param>
/// <param name="SubjectId">Always <c>null</c>: the streams work on no single subject.</param>
/// <param name="Retrying">For <c>requests</c>, true while a batch cannot be sent and is tried again.</param>
/// <param name="Rereading">For <c>graph</c>, true while the projection rebuilds from its topic.</param>
public sealed record ConsumptionProgressDto(
    string Source, long Pending, long Applied, string? SubjectId, bool Retrying, bool Rereading = false);
