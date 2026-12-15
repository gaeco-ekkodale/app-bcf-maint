// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

import { type QueryKey, useQueryClient } from '@tanstack/react-query'
import { useRef, useState } from 'react'
import { API_BASE } from '../../api/client'
import ProgressSnackbar from '../progress/ProgressSnackbar'
import { GERMAN_PROGRESS_TEXTS, type ProgressActivity, type ProgressKind } from '../progress/progressBoard'
import { type ConsumptionProgress, useConsumptionProgress } from './useConsumptionProgress'

type Source = {
  kind: ProgressKind
  busy: string
  done: string
  failed?: string
  /** True when applied counts what is done; otherwise it is a read position. */
  counts?: boolean
  /** Queries showing what the stream brings, refetched once it is through. */
  refetch: QueryKey[]
}

/** The streams of bcfMaint's progress hub, in the order of the snackbar. */
const SOURCES: Record<string, Source> = {
  requests: {
    kind: 'send',
    busy: 'Änderungen werden in den Gebäudegraph geschrieben',
    done: 'Gebäudegraph aktualisiert',
    failed: 'Gebäudegraph gerade nicht erreichbar – wird automatisch wiederholt',
    counts: true,
    // Topics written by other users or BCF programs show once their changes went out.
    refetch: [['topics'], ['node-topics']],
  },
  graph: {
    kind: 'consume',
    busy: 'Gebäudegraph wird gelesen',
    done: 'Gebäudegraph aktuell',
    refetch: [['projects'], ['elements'], ['node-context'], ['node-topics']],
  },
}

const ORDER = Object.keys(SOURCES)

const isBusy = (progress: ConsumptionProgress) => progress.pending > 0 || progress.rereading || progress.retrying

const activityOf = (progress: ConsumptionProgress, config: Source): ProgressActivity => {
  const counted = !config.counts
    ? { left: progress.pending, position: progress.applied }
    : progress.pending > 0
      ? { done: progress.applied, total: progress.applied + progress.pending }
      : {}
  if (progress.retrying)
    return { id: progress.source, kind: config.kind, title: config.failed ?? `${config.busy} stockt – wird wiederholt`, error: true, ...counted }
  return {
    id: progress.source,
    kind: config.kind,
    title: progress.rereading ? `${config.busy} (von Anfang an)` : config.busy,
    doneTitle: config.done,
    ...counted,
  }
}

/**
 * The progress of bcfMaint's own server, from its progress hub: the graph it reads and the graph
 * changes of the requests it sends. Once a stream is through, the queries showing its data are
 * refetched, so requests and buildings of other users appear without polling. With `silent` only the
 * refetch runs (the node viewer, which sits next to the app and shows no progress of its own).
 */
export default function ConsumptionProgressSnackbar({ silent = false }: { silent?: boolean }) {
  const queryClient = useQueryClient()
  const [activities, setActivities] = useState<ProgressActivity[]>([])
  const seen = useRef(new Map<string, ConsumptionProgress>())

  useConsumptionProgress(`${API_BASE}/hubs/progress`, (streams) => {
    const next: ProgressActivity[] = []
    for (const progress of [...streams].sort((a, b) => ORDER.indexOf(a.source) - ORDER.indexOf(b.source))) {
      const config = SOURCES[progress.source]
      if (!config) continue
      const previous = seen.current.get(progress.source)
      seen.current.set(progress.source, progress)

      if (isBusy(progress)) {
        next.push(activityOf(progress, config))
        continue
      }

      // Through. A small batch between two messages shows only in a changed applied.
      if (previous && (isBusy(previous) || previous.applied !== progress.applied))
        for (const queryKey of config.refetch) void queryClient.invalidateQueries({ queryKey })
    }
    if (!silent) setActivities(next)
  })

  return silent ? null : <ProgressSnackbar activities={activities} texts={GERMAN_PROGRESS_TEXTS} locale="de-DE" />
}
