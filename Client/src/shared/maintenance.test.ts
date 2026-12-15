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
import type { Catalog, NodeTicket, Topic, TopicEvent } from '../api/bcf'
import {
  graphFacts,
  importRoles,
  mayImport,
  nodeCondition,
  openCount,
  reportFeedback,
  reportPreview,
  roleSummary,
  statusActions,
  statusFeedback,
  statusHistory,
  waitingFor,
  workflowSteps,
} from './maintenance'

// The values of ontology/mont-bcf-catalog.json that the rules look at.
const catalog = (role: Catalog['role'] = 'operator') =>
  ({
    role,
    extensions: {
      topic_type: {
        name: 'Anfrageart',
        items: [
          { code: 'fault', label: 'Störung', failure: true, creates_order: true },
          { code: 'defect', label: 'Mangel', failure: false, creates_order: true },
          { code: 'information', label: 'Information', failure: false, creates_order: false },
        ],
      },
      topic_status: {
        name: 'Status',
        items: [
          { code: 'open', label: 'Offen', initial: true, open: true },
          { code: 'accepted', label: 'Angenommen', open: true },
          { code: 'rejected', label: 'Abgelehnt', open: false },
          { code: 'in_progress', label: 'In Bearbeitung', open: true },
          { code: 'done', label: 'Durchgeführt', open: false },
          { code: 'withdrawn', label: 'Zurückgenommen', open: false },
          { code: 'closed', label: 'Geschlossen', open: false },
        ],
      },
      priority: {
        name: 'Priorität',
        items: [
          { code: 'normal', label: 'Normal' },
          { code: 'critical', label: 'Kritisch', failed_state: true },
        ],
      },
      topic_label: { name: 'Gewerk', items: [] },
      stage: { name: 'Phase', items: [] },
    },
    roles: {
      operator: { name: 'Betreiber / FM', statuses: ['accepted', 'rejected', 'withdrawn', 'closed'], project_actions: ['update', 'createTopic', 'createDocument'] },
      provider: { name: 'Dienstleister', statuses: ['in_progress', 'done'], project_actions: ['createTopic', 'createDocument'] },
      reporter: { name: 'Nutzer / Melder', statuses: [], project_actions: ['createTopic', 'createDocument'] },
    },
  }) as unknown as Catalog

const topic = (status: string, extra: Partial<Topic> = {}): Topic => ({
  guid: 't1',
  server_assigned_id: 'BCF-00012',
  title: 'Tür schließt nicht',
  topic_type: 'Störung',
  priority: 'Normal',
  topic_status: status,
  creation_date: '2026-11-24T09:00:00Z',
  creation_author: 'melder',
  ...extra,
})

const event = (date: string, status: string): TopicEvent => ({ topic_guid: 't1', date, author: 'x', actions: [{ type: 'status_updated', value: status }] })

describe('maintenance flow', () => {
  it('collects the statuses reached with their first date', () => {
    const history = statusHistory(catalog(), topic('Durchgeführt'), [
      event('2026-11-24T11:00:00Z', 'Durchgeführt'),
      event('2026-11-24T10:00:00Z', 'Angenommen'),
    ])
    expect([...history.entries()]).toEqual([
      ['open', '2026-11-24T09:00:00Z'],
      ['accepted', '2026-11-24T10:00:00Z'],
      ['done', '2026-11-24T11:00:00Z'],
    ])
    expect([...statusHistory(catalog(), topic('Angenommen')).keys()]).toEqual(['open', 'accepted'])
  })

  it('shows each step with its effect in the building graph', () => {
    const open = topic('Offen')
    const steps = workflowSteps(catalog(), open, statusHistory(catalog(), open), 'Haustür')
    expect(steps.map((s) => [s.title, s.state])).toEqual([['Gemeldet', 'done'], ['Angenommen', 'current'], ['Durchgeführt', 'todo']])
    expect(steps[0].effects).toEqual(['Verweis an „Haustür“', 'Ausfallereignis', 'Zustand „Beeinträchtigt“'])
    expect(steps[2].effects).toEqual(['Wartungsmaßnahme mit Nachweis', 'Zustand „In Betrieb“'])

    const rejected = topic('Abgelehnt', { topic_type: 'Mangel', priority: 'Kritisch' })
    const skipped = workflowSteps(catalog(), rejected, statusHistory(catalog(), rejected))
    expect(skipped.map((s) => s.state)).toEqual(['done', 'skipped', 'skipped'])
    expect(skipped[0].effects).toEqual(['Verweis am Objekt'])
  })

  it('tells state, order and activity on the object', () => {
    const values = (t: Topic, events: TopicEvent[] = []) => graphFacts(catalog(), t, statusHistory(catalog(), t, events)).map((f) => f.value)
    expect(values(topic('Offen', { priority: 'Kritisch' }))).toEqual(['Ausgefallen', 'noch keiner', 'noch keine'])
    expect(values(topic('Angenommen'))).toEqual(['Beeinträchtigt', 'angenommen', 'noch keine'])
    expect(values(topic('Durchgeführt'), [event('2026-11-24T10:00:00Z', 'Angenommen')])).toEqual(['In Betrieb', 'durchgeführt', 'durchgeführt'])
    expect(values(topic('Zurückgenommen'), [event('2026-11-24T10:00:00Z', 'Angenommen')])).toEqual(['Beeinträchtigt', 'storniert', 'noch keine'])
    expect(values(topic('Offen', { topic_type: 'Information' }))).toEqual(['unverändert', 'keiner', 'noch keine'])
  })

  it('offers the next step as main action, done with proof for the provider', () => {
    const operator = statusActions(catalog(), topic('Offen', { authorization: { topic_status: ['Offen', 'Angenommen', 'Abgelehnt', 'Zurückgenommen', 'Geschlossen'] } }))
    expect(operator.primary?.verb).toBe('Annehmen')
    expect(operator.secondary.map((a) => [a.verb, a.needsReason])).toEqual([['Ablehnen', true], ['Zurücknehmen', true], ['Schließen', false]])

    // The server lists done only once a proof is there; the provider gets it anyway.
    const provider = statusActions(catalog('provider'), topic('Angenommen', { authorization: { topic_status: ['Angenommen', 'In Bearbeitung'] } }))
    expect(provider.primary).toEqual({ code: 'done', label: 'Durchgeführt', verb: 'Als durchgeführt melden', needsReason: false, withProof: true })
    expect(provider.secondary.map((a) => a.code)).toEqual(['in_progress'])

    const waiting = statusActions(catalog(), topic('Angenommen', { authorization: { topic_status: ['Angenommen', 'Zurückgenommen', 'Geschlossen'] } }))
    expect(waiting.primary).toBeUndefined()
    expect(waitingFor(catalog(), topic('Angenommen'))).toBe('Wartet auf die Rückmeldung der Durchführung mit Nachweis durch Dienstleister.')
    expect(waitingFor(catalog('provider'), topic('Offen'))).toBe('Wartet auf die Annahme durch Betreiber / FM.')
  })

  it('says what the role may do', () => {
    expect(roleSummary(catalog())).toBe('Kann Anfragen melden, annehmen, ablehnen, zurücknehmen und schließen.')
    expect(roleSummary(catalog('reporter'))).toBe('Kann Anfragen melden und kommentieren.')
  })

  it('lets only roles with the project action update import BCF-XML', () => {
    expect(mayImport(catalog('provider'), { authorization: { project_actions: ['createTopic', 'createDocument'] } })).toBe(false)
    expect(mayImport(catalog('provider'), { authorization: { project_actions: ['update', 'createTopic'] } })).toBe(true)
    // Without the project's authorization the catalog role decides.
    expect(mayImport(catalog('operator'), {})).toBe(true)
    expect(mayImport(catalog('reporter'))).toBe(false)
    expect(importRoles(catalog())).toBe('Betreiber / FM')
  })

  it('confirms reports and status changes with their effect in the building graph', () => {
    expect(reportPreview(catalog(), { topic_type: 'Störung', priority: 'Kritisch' })).toBe('Im Gebäudegraph: Verweis am Objekt, Ausfallereignis und Zustand „Ausgefallen“.')
    expect(reportPreview(catalog(), { topic_type: 'Information' })).toMatch(/kein Wartungsauftrag/)
    expect(reportFeedback(catalog(), topic('Offen'), 'Haustür')).toBe(
      'Störung BCF-00012 gemeldet und im Gebäudegraph mit „Haustür“ verknüpft. Dort stehen jetzt ein Ausfallereignis und der Zustand „Beeinträchtigt“.',
    )
    const accepted = new Map([['open', undefined], ['accepted', undefined]])
    expect(statusFeedback(catalog(), topic('Angenommen'), new Map([['open', undefined]]), 'Haustür')).toBe(
      'Angenommen. Im Gebäudegraph entsteht an „Haustür“ der Wartungsauftrag BCF-00012.',
    )
    expect(statusFeedback(catalog(), topic('Zurückgenommen'), accepted)).toMatch(/storniert – gelöscht wird nichts/)
    expect(statusFeedback(catalog(), topic('Durchgeführt'), accepted)).toMatch(/wieder in Betrieb/)
  })

  it('derives the state of an object from its requests', () => {
    const ticket = (status: string, status_code: string, extra: Partial<Topic> = {}): NodeTicket => ({ use_case_id: 'u', project_id: 'p', topic: topic(status, extra), status_code })
    expect(nodeCondition(catalog(), [])).toMatchObject({ value: 'Keine Störung gemeldet' })
    expect(nodeCondition(catalog(), [ticket('Offen', 'open', { priority: 'Kritisch' }), ticket('Angenommen', 'accepted')])).toMatchObject({
      value: 'Ausgefallen',
      note: '2 offene Störungen',
    })
    expect(nodeCondition(catalog(), [ticket('Durchgeführt', 'done')])).toMatchObject({ value: 'In Betrieb', tone: 'success' })
    expect(nodeCondition(catalog(), [ticket('Abgelehnt', 'rejected')])).toMatchObject({ value: 'Keine offene Störung' })
    expect(openCount(catalog(), [ticket('Offen', 'open'), ticket('Durchgeführt', 'done')])).toBe(1)
  })
})
