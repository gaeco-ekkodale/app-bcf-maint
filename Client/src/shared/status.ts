// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

import type { Catalog, Topic } from '../api/bcf'

/** Status code of a topic (labels are what BCF shows, codes what the rules use). */
export function statusCode(catalog: Catalog | undefined, label: string | undefined): string | undefined {
  return catalog?.extensions.topic_status.items.find((i) => i.label === label)?.code
}

/** Tailwind classes of a status badge. */
export function statusTone(code: string | undefined): string {
  switch (code) {
    case 'open':
      return 'bg-amber-100 text-amber-900'
    case 'accepted':
    case 'in_progress':
      return 'bg-primary/10 text-primary'
    case 'done':
    case 'closed':
      return 'bg-emerald-100 text-emerald-900'
    case 'rejected':
    case 'withdrawn':
      return 'bg-gray-200 text-gray-700'
    default:
      return 'bg-gray-100 text-gray-700'
  }
}

/**
 * The status changes a user can make now: the topic's authorization (includeAuthorization) minus the
 * current status. Done needs a proof upload first (BR-08), withdrawal a reason (BR-09).
 */
export function nextStatuses(catalog: Catalog | undefined, topic: Topic): { label: string; code: string; needsProof: boolean; needsReason: boolean }[] {
  const allowed = topic.authorization?.topic_status ?? []
  return allowed
    .filter((label) => label !== topic.topic_status)
    .map((label) => {
      const code = statusCode(catalog, label) ?? label
      return { label, code, needsProof: code === 'done', needsReason: code === 'withdrawn' || code === 'rejected' }
    })
}

/** OData filter of the topic list (BCF 3.0 3.2.1). */
export function topicFilter(status?: string, type?: string, label?: string): string | undefined {
  const quote = (v: string) => `'${v.replace(/'/g, "''")}'`
  const parts = [
    status ? `topic_status eq ${quote(status)}` : undefined,
    type ? `topic_type eq ${quote(type)}` : undefined,
    label ? `labels/any(l: l eq ${quote(label)})` : undefined,
  ].filter(Boolean)
  return parts.length ? parts.join(' and ') : undefined
}

export function formatDate(value: string | undefined): string {
  if (!value) return '—'
  const date = new Date(value)
  return Number.isNaN(date.getTime()) ? value : date.toLocaleString('de-DE', { dateStyle: 'short', timeStyle: 'short' })
}

export async function fileToBase64(file: Blob): Promise<string> {
  const buffer = await file.arrayBuffer()
  let binary = ''
  const bytes = new Uint8Array(buffer)
  for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode(...bytes.subarray(i, i + 0x8000))
  return btoa(binary)
}
