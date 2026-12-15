// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

namespace Gaeco.BcfMaint.Infrastructure;

/// <summary>Told after new outbox messages were committed, so they go out without polling.</summary>
public interface IOutboxNotifier
{
    void OutboxWritten();
}
