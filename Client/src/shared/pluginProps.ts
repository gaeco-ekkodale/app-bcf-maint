// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

import type { ComponentType } from 'react'

// The props the PluginHost passes to every plugin, app and viewer alike. Read them defensively
// (`selection ?? null`, `select?.(…)`): a host without the viewer bar passes none of them.

/** What is selected, shared by the app and the viewers. */
export type Selection = { nodeId: string; classification?: string; useCaseId?: string }

export type FileRef = { url: string; format?: string; mimeType?: string; title?: string }

export type ShowSnackbar = (message: string, severity?: 'success' | 'info' | 'warning' | 'error', options?: unknown) => void

export type PluginProps = {
  showSnackbar?: ShowSnackbar
  /** What is selected now, shared by the app and the viewers. */
  selection?: Selection | null
  /** Changes the selection; `showViewers` opens the host's viewer bar. */
  select?: (selection: Selection | null, options?: { showViewers?: boolean }) => void
  /** Shows a file in the matching format viewer (PDF, IFC …). */
  FileViewer?: ComponentType<{ file: FileRef }>
}

/** A viewer gets the file as well, if it is a format viewer. */
export type ViewerProps = PluginProps & { file?: FileRef }
