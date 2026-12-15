// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

import { describe, expect, it } from 'vitest'
import type { Catalog, Topic } from '../api/bcf'
import { nextStatuses, statusCode, topicFilter } from './status'

const catalog = {
  extensions: {
    topic_status: {
      name: 'Status',
      items: [
        { code: 'open', label: 'Offen' },
        { code: 'accepted', label: 'Angenommen' },
        { code: 'done', label: 'Durchgeführt' },
        { code: 'withdrawn', label: 'Zurückgenommen' },
      ],
    },
  },
} as unknown as Catalog

describe('status', () => {
  it('maps labels to codes', () => {
    expect(statusCode(catalog, 'Angenommen')).toBe('accepted')
    expect(statusCode(catalog, 'Unbekannt')).toBeUndefined()
  })

  it('offers the authorized statuses except the current one, done with proof, withdrawal with reason', () => {
    const topic = { topic_status: 'Angenommen', authorization: { topic_status: ['Angenommen', 'Durchgeführt', 'Zurückgenommen'] } } as Topic
    expect(nextStatuses(catalog, topic)).toEqual([
      { label: 'Durchgeführt', code: 'done', needsProof: true, needsReason: false },
      { label: 'Zurückgenommen', code: 'withdrawn', needsProof: false, needsReason: true },
    ])
  })

  it('builds the OData filter and escapes quotes', () => {
    expect(topicFilter()).toBeUndefined()
    expect(topicFilter('Offen', undefined, "O'Brien")).toBe("topic_status eq 'Offen' and labels/any(l: l eq 'O''Brien')")
  })
})
