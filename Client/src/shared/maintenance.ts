// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

import type { Catalog, CatalogItem, NodeTicket, Project, Topic, TopicEvent } from '../api/bcf'
import { nextStatuses } from './status'

/*
  The maintenance flow of a request in the words of the use case (USEC-001 2.8, 5.1): what each step
  writes into the building graph - link, failure event and state, order, maintenance activity - by
  the same rules as the server's GraphLinkService. The graph itself is not read here; these texts say
  what bcfMaint writes there.
*/

export type Tone = 'neutral' | 'info' | 'warning' | 'danger' | 'success'

/** A key fact for a card: "Zustand: Beeinträchtigt". */
export type Fact = { label: string; value: string; tone: Tone; note?: string }

const find = (items: CatalogItem[], value: string | undefined) =>
  value === undefined ? undefined : (items.find((i) => i.label === value) ?? items.find((i) => i.code === value))

const typeOf = (catalog: Catalog, topic: Pick<Topic, 'topic_type'>) => find(catalog.extensions.topic_type.items, topic.topic_type)

/** Status code of a request; like the server, the code is accepted in place of the label. */
export const statusOf = (catalog: Catalog, topic: Pick<Topic, 'topic_status'>) =>
  find(catalog.extensions.topic_status.items, topic.topic_status)?.code

/** The label BCF shows for a status code: "done" -> "Durchgeführt". */
export const statusLabel = (catalog: Catalog, code: string) =>
  catalog.extensions.topic_status.items.find((i) => i.code === code)?.label ?? code

/** A fault: reporting it writes a failure event and a state on its object (BR-10). */
export const isFault = (catalog: Catalog, topic: Pick<Topic, 'topic_type'>) => typeOf(catalog, topic)?.failure === true

/** Acceptance creates the maintenance order, except for information (A6); an unknown type does, like on the server. */
export const createsOrder = (catalog: Catalog, topic: Pick<Topic, 'topic_type'>) => typeOf(catalog, topic)?.creates_order !== false

/** The state a fault sets on its object: "Ausgefallen" with a priority like Kritisch (FailedState), else "Beeinträchtigt". */
export function faultState(catalog: Catalog, topic: Pick<Topic, 'priority'>): 'Ausgefallen' | 'Beeinträchtigt' {
  return find(catalog.extensions.priority.items, topic.priority)?.failed_state ? 'Ausgefallen' : 'Beeinträchtigt'
}

const at = (target?: string) => (target ? `an „${target}“` : 'am Objekt')

/**
 * The statuses a request went through and when each was reached first: the creation date for the
 * initial status, the status_updated events for the others, the current status in any case.
 */
export function statusHistory(catalog: Catalog, topic: Topic, events: TopicEvent[] = []): Map<string, string | undefined> {
  const reached = new Map<string, string | undefined>()
  const initial = catalog.extensions.topic_status.items.find((i) => i.initial)?.code
  if (initial) reached.set(initial, topic.creation_date)
  const time = (date: string) => Date.parse(date) || 0
  for (const event of [...events].sort((a, b) => time(a.date) - time(b.date))) {
    for (const action of event.actions) {
      if (action.type !== 'status_updated') continue
      const code = find(catalog.extensions.topic_status.items, action.value)?.code
      if (code && !reached.has(code)) reached.set(code, event.date)
    }
  }
  const current = statusOf(catalog, topic)
  if (current && !reached.has(current)) reached.set(current, undefined)
  return reached
}

export type StepState = 'done' | 'current' | 'todo' | 'skipped'
export type Step = { code: string; title: string; effects: string[]; state: StepState; date?: string }

/**
 * The three steps of a request (USEC-001 5.1) and what each one writes into the building graph:
 * reported -> link (fault: failure event and state), accepted -> order, done -> maintenance activity
 * with proof (fault: back in operation). Steps a rejected or withdrawn request never takes are skipped.
 */
export function workflowSteps(catalog: Catalog, topic: Topic, history: Map<string, string | undefined>, target?: string): Step[] {
  const fault = isFault(catalog, topic)
  const current = statusOf(catalog, topic)
  const stopped = !history.has('done') && (current === 'rejected' || current === 'withdrawn' || current === 'closed')
  const steps = [
    {
      code: 'open',
      title: 'Gemeldet',
      effects: [`Verweis ${at(target)}`, ...(fault ? ['Ausfallereignis', `Zustand „${faultState(catalog, topic)}“`] : [])],
    },
    { code: 'accepted', title: 'Angenommen', effects: createsOrder(catalog, topic) ? ['Wartungsauftrag'] : ['kein Wartungsauftrag (Information)'] },
    { code: 'done', title: 'Durchgeführt', effects: ['Wartungsmaßnahme mit Nachweis', ...(fault ? ['Zustand „In Betrieb“'] : [])] },
  ]
  let pending = false
  return steps.map((step): Step => {
    if (history.has(step.code)) return { ...step, state: 'done', date: history.get(step.code) }
    if (stopped) return { ...step, state: 'skipped' }
    const state = pending ? 'todo' : 'current'
    pending = true
    return { ...step, state }
  })
}

/** What the request has changed on its object in the building graph so far: state, order, maintenance activity. */
export function graphFacts(catalog: Catalog, topic: Topic, history: Map<string, string | undefined>): Fact[] {
  const current = statusOf(catalog, topic)
  const done = history.has('done')
  const fault = isFault(catalog, topic)
  const failed = faultState(catalog, topic)

  const state: Fact = !fault
    ? { label: 'Zustand', value: 'unverändert', tone: 'neutral', note: 'nur Störungen ändern den Zustand' }
    : done
      ? { label: 'Zustand', value: 'In Betrieb', tone: 'success', note: 'sofern keine weitere Störung offen ist' }
      : { label: 'Zustand', value: failed, tone: failed === 'Ausgefallen' ? 'danger' : 'warning' }

  const order: Fact = !createsOrder(catalog, topic)
    ? { label: 'Wartungsauftrag', value: 'keiner', tone: 'neutral', note: 'Information ohne Auftrag' }
    : !history.has('accepted')
      ? { label: 'Wartungsauftrag', value: current === 'rejected' ? 'keiner (abgelehnt)' : 'noch keiner', tone: 'neutral' }
      : current === 'withdrawn'
        ? { label: 'Wartungsauftrag', value: 'storniert', tone: 'neutral', note: 'nichts gelöscht' }
        : { label: 'Wartungsauftrag', value: done ? 'durchgeführt' : 'angenommen', tone: done ? 'success' : 'info' }

  const activity: Fact = done
    ? { label: 'Wartungsmaßnahme', value: 'durchgeführt', tone: 'success', note: 'mit Nachweis' }
    : { label: 'Wartungsmaßnahme', value: 'noch keine', tone: 'neutral' }

  return [state, order, activity]
}

export type StatusAction = { code: string; label: string; verb: string; needsReason: boolean; withProof: boolean }

const VERBS: Record<string, string> = {
  accepted: 'Annehmen',
  rejected: 'Ablehnen',
  in_progress: 'In Bearbeitung nehmen',
  done: 'Als durchgeführt melden',
  withdrawn: 'Zurücknehmen',
  closed: 'Schließen',
}

/** The status a request waits for next: the main action of its detail view. */
const NEXT: Record<string, string> = {
  open: 'accepted',
  accepted: 'done',
  in_progress: 'done',
  done: 'closed',
  rejected: 'closed',
  withdrawn: 'closed',
}

/**
 * The status changes the user can make now, the main one apart: what the server allows
 * (authorization.topic_status), plus "done" for a role that may report it on an accepted request -
 * the server offers it only once a proof is there (BR-08), the view uploads the proof in the same step.
 */
export function statusActions(catalog: Catalog, topic: Topic): { primary?: StatusAction; secondary: StatusAction[] } {
  const current = statusOf(catalog, topic)
  const allowed = nextStatuses(catalog, topic)
  const mayReportDone = (catalog.roles?.[catalog.role]?.statuses ?? []).includes('done') && (current === 'accepted' || current === 'in_progress')
  if (mayReportDone && !allowed.some((s) => s.code === 'done'))
    allowed.push({ label: statusLabel(catalog, 'done'), code: 'done', needsProof: true, needsReason: false })

  const actions = allowed.map((s): StatusAction => ({
    code: s.code,
    label: s.label,
    verb: VERBS[s.code] ?? `→ ${s.label}`,
    needsReason: s.needsReason,
    withProof: s.code === 'done',
  }))
  const next = current ? NEXT[current] : undefined
  const primary = actions.find((a) => a.code === next)
  return { primary, secondary: actions.filter((a) => a !== primary) }
}

/** What a status change does, shown under its button. */
export function actionHint(catalog: Catalog, topic: Topic, code: string): string {
  switch (code) {
    case 'accepted':
      return createsOrder(catalog, topic)
        ? 'Legt im Gebäudegraph den Wartungsauftrag am Objekt an.'
        : 'Als Information entsteht kein Wartungsauftrag.'
    case 'done':
      return `Mit Nachweis, z. B. Prüfprotokoll als PDF oder Foto. Legt im Gebäudegraph die Wartungsmaßnahme an${
        isFault(catalog, topic) ? '; das Objekt ist danach wieder in Betrieb' : ''
      }.`
    case 'in_progress':
      return 'Zeigt, dass der Auftrag bearbeitet wird. Der Gebäudegraph ändert sich dadurch nicht.'
    case 'closed':
      return 'Schließt die Anfrage ab. Der Gebäudegraph ändert sich dadurch nicht.'
    case 'rejected':
      return 'Es entsteht kein Wartungsauftrag. Die Begründung wird als Kommentar gespeichert.'
    case 'withdrawn':
      return 'Ein vorhandener Wartungsauftrag wird im Gebäudegraph storniert, gelöscht wird nichts. Die Begründung wird als Kommentar gespeichert.'
    default:
      return ''
  }
}

const WAITING: Record<string, string> = {
  accepted: 'die Annahme',
  done: 'die Rückmeldung der Durchführung mit Nachweis',
  closed: 'den Abschluss',
}

/** Whom the request waits for, when the user has no main action: "Wartet auf die Annahme durch Betreiber / FM." */
export function waitingFor(catalog: Catalog, topic: Topic): string {
  const current = statusOf(catalog, topic)
  if (current === 'closed') return 'Die Anfrage ist abgeschlossen.'
  const next = current ? NEXT[current] : undefined
  if (!next) return ''
  const roles = Object.values(catalog.roles ?? {})
    .filter((r) => Array.isArray(r?.statuses) && r.statuses.includes(next))
    .map((r) => r.name)
  return `Wartet auf ${WAITING[next]}${roles.length ? ` durch ${roles.join(' oder ')}` : ''}.`
}

const list = (items: string[]) => (items.length > 1 ? `${items.slice(0, -1).join(', ')} und ${items[items.length - 1]}` : items[0] ?? '')

/** What the user's role may do, for the header: "Kann Anfragen melden, annehmen, ablehnen, zurücknehmen und schließen." */
export function roleSummary(catalog: Catalog): string {
  const verbs = (catalog.roles?.[catalog.role]?.statuses ?? [])
    .map((code) => VERBS[code])
    .filter(Boolean)
    .map((verb) => verb.charAt(0).toLowerCase() + verb.slice(1))
  return `Kann Anfragen ${list(['melden', ...(verbs.length ? verbs : ['kommentieren'])])}.`
}

/**
 * BCF-XML import needs the project action update (operators): the file brings statuses and authors of
 * its own. The project's authorization decides; without it, the catalog role does.
 */
export function mayImport(catalog: Catalog, project?: Pick<Project, 'authorization'>): boolean {
  return project?.authorization?.project_actions?.includes('update') ?? catalog.role === 'operator'
}

/** The roles that may import BCF-XML, for the hint to everybody else: "Betreiber / FM". */
export function importRoles(catalog: Catalog): string {
  const names = Object.values(catalog.roles ?? {})
    .filter((r) => r?.project_actions?.includes('update'))
    .map((r) => r.name)
  return names.length ? names.join(' oder ') : (catalog.roles?.operator?.name ?? 'Betreiber')
}

/** What a report of this type and priority will write into the building graph, shown before sending it. */
export function reportPreview(catalog: Catalog, report: Pick<Topic, 'topic_type' | 'priority'>): string {
  if (isFault(catalog, report)) return `Im Gebäudegraph: Verweis am Objekt, Ausfallereignis und Zustand „${faultState(catalog, report)}“.`
  if (!createsOrder(catalog, report)) return 'Nur ein Hinweis: Verweis am Objekt, es entsteht kein Wartungsauftrag.'
  return 'Im Gebäudegraph: Verweis am Objekt; nach der Annahme folgt der Wartungsauftrag.'
}

/** The confirmation of a new report, with its link in the building graph. */
export function reportFeedback(catalog: Catalog, topic: Topic, target?: string): string {
  const linked = `${topic.topic_type ?? 'Anfrage'} ${topic.server_assigned_id} gemeldet und im Gebäudegraph ${target ? `mit „${target}“` : 'mit dem Objekt'} verknüpft.`
  return isFault(catalog, topic) ? `${linked} Dort stehen jetzt ein Ausfallereignis und der Zustand „${faultState(catalog, topic)}“.` : linked
}

/**
 * The confirmation of a status change with what it changed in the building graph. `before` is the
 * history before the change (a withdrawal cancels an order only if the request had been accepted).
 */
export function statusFeedback(catalog: Catalog, topic: Topic, before: Map<string, string | undefined>, target?: string): string {
  const id = topic.server_assigned_id
  switch (statusOf(catalog, topic)) {
    case 'accepted':
      return createsOrder(catalog, topic)
        ? `Angenommen. Im Gebäudegraph entsteht ${at(target)} der Wartungsauftrag ${id}.`
        : 'Angenommen. Als Information entsteht kein Wartungsauftrag.'
    case 'in_progress':
      return 'In Bearbeitung. Der Gebäudegraph ändert sich erst mit der Rückmeldung.'
    case 'done':
      return `Als durchgeführt gemeldet. Im Gebäudegraph steht ${at(target)} jetzt die Wartungsmaßnahme mit Nachweis${
        isFault(catalog, topic) ? '; das Objekt ist wieder in Betrieb, sofern keine weitere Störung offen ist' : ''
      }.`
    case 'withdrawn':
      return before.has('accepted') && createsOrder(catalog, topic)
        ? `Zurückgenommen. Der Wartungsauftrag ${id} ist im Gebäudegraph storniert – gelöscht wird nichts.`
        : 'Zurückgenommen. Im Gebäudegraph wird nichts gelöscht.'
    case 'rejected':
      return 'Abgelehnt. Es entsteht kein Wartungsauftrag.'
    case 'closed':
      return 'Geschlossen. Die Anfrage ist abgeschlossen.'
    default:
      return `Status: ${topic.topic_status ?? '—'}.`
  }
}

/**
 * The state of an object as its requests tell it (node viewer): failed or degraded while a fault is
 * open, in operation after the latest fault was done.
 */
export function nodeCondition(catalog: Catalog, tickets: NodeTicket[]): Fact {
  const code = (t: NodeTicket) => t.status_code ?? statusOf(catalog, t.topic)
  const isOpen = (t: NodeTicket) => catalog.extensions.topic_status.items.find((i) => i.code === code(t))?.open === true
  const faults = tickets.filter((t) => isFault(catalog, t.topic))
  const open = faults.filter(isOpen)
  if (open.length) {
    const failed = open.some((t) => faultState(catalog, t.topic) === 'Ausgefallen')
    return {
      label: 'Zustand',
      value: failed ? 'Ausgefallen' : 'Beeinträchtigt',
      tone: failed ? 'danger' : 'warning',
      note: `${open.length} offene Störung${open.length === 1 ? '' : 'en'}`,
    }
  }
  const latest = [...faults].sort((a, b) => (Date.parse(b.topic.creation_date) || 0) - (Date.parse(a.topic.creation_date) || 0))[0]
  if (latest && code(latest) === 'done')
    return { label: 'Zustand', value: 'In Betrieb', tone: 'success', note: `Störung ${latest.topic.server_assigned_id} behoben` }
  return { label: 'Zustand', value: faults.length ? 'Keine offene Störung' : 'Keine Störung gemeldet', tone: 'neutral' }
}

/** Number of open requests on an object (any type). */
export const openCount = (catalog: Catalog, tickets: NodeTicket[]) =>
  tickets.filter((t) => catalog.extensions.topic_status.items.find((i) => i.code === (t.status_code ?? statusOf(catalog, t.topic)))?.open).length
