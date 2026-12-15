// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { ApiError } from './api/client'
import { bcfApi, type Topic } from './api/bcf'
import { ReportForm } from './components/ReportForm'
import { topicLink } from './shared/routing'
import { PluginShell } from './shared/PluginShell'
// The exposed module brings its styles itself: main.tsx (with index.css) only runs standalone.
import './index.css'
import { formatDate, statusTone } from './shared/status'
import { className, objectName } from './shared/labels'
import { nodeCondition, openCount, reportFeedback } from './shared/maintenance'
import { btn } from './shared/buttons'
import { Disclosure, EmptyState, ErrorBox, FactCards, Fields, Notice, Spinner } from './shared/ui'
import type { ViewerProps } from './shared/pluginProps'
import ConsumptionProgressSnackbar from './features/ConsumptionProgress/ConsumptionProgressSnackbar'

const openTopic = (useCase: string, project: string, topic: string) => {
  window.location.assign(topicLink(useCase, project, topic))
}

/**
 * Viewer "Tickets" (PBI 9999) in the PluginHost's viewer bar: the selected element, space, system or
 * building with its state as its requests tell it, the fault report on it (PBI 9997, 5.1 steps 1-2) as
 * the main action, and its requests, each opening the request in the app. The node is the host's selection,
 * looked up in its use case, or in the use cases assigned to bcfMaint when the selection names none.
 */
function Tickets({ nodeId, useCase }: { nodeId: string; useCase?: string }) {
  const context = useQuery({ queryKey: ['node-context', nodeId, useCase], queryFn: () => bcfApi.nodeContext(nodeId, useCase) })
  const tickets = useQuery({ queryKey: ['node-topics', nodeId, useCase], queryFn: () => bcfApi.nodeTopics(nodeId, useCase) })
  const catalog = useQuery({ queryKey: ['catalog'], queryFn: bcfApi.catalog })
  const [reporting, setReporting] = useState(false)
  const [created, setCreated] = useState<{ project: string; topic: Topic; text: string }>()

  if (context.isLoading || tickets.isLoading) return <Spinner label="Wartungsanfragen werden geladen…" />
  // 404/422: the node is in no use case assigned to bcfMaint - nothing linked (as BACtwin's viewer).
  if (context.error instanceof ApiError && [404, 422].includes(context.error.status))
    return (
      <EmptyState title="Keine Wartungsanfragen für dieses Objekt.">
        bcfMaint betreut Bauteile, Räume und Anlagen der Gebäude in den Use Cases, die ihm zugeordnet sind; dieses Objekt gehört nicht dazu.
      </EmptyState>
    )
  if (context.error) return <ErrorBox error={context.error} prefix="Objekt nicht geladen" />
  if (tickets.error) return <ErrorBox error={tickets.error} prefix="Wartungsanfragen nicht geladen" />

  const ctx = context.data!
  const list = tickets.data!
  const name = objectName(ctx)
  const kind = className(ctx.classification)
  const canReport = !!ctx.project_id && !!catalog.data

  return (
    <div className="min-h-0 flex-1 space-y-3 overflow-y-auto p-3 text-sm">
      <header className="space-y-1">
        <div className="flex flex-wrap items-start gap-2">
          <div className="min-w-0 flex-1">
            <h3 className="text-base font-semibold text-gray-900 [overflow-wrap:anywhere]" title={ctx.name}>{name}</h3>
            <p className="text-xs text-gray-500">{[kind !== name ? kind : undefined, ctx.project_name].filter(Boolean).join(' · ')}</p>
          </div>
          {canReport && !reporting && (
            <button className={btn.primary} onClick={() => { setCreated(undefined); setReporting(true) }}>Störung melden</button>
          )}
        </div>
        <p className="text-xs text-gray-600">
          Wartungsanfragen zu diesem Objekt. Eine Meldung wird im BCF-Format gespeichert – dem offenen buildingSMART-Standard für
          bauteilbezogene Meldungen – und im Gebäudegraph mit dem Objekt verknüpft.
        </p>
      </header>

      {catalog.data && (
        <FactCards facts={[
          nodeCondition(catalog.data, list),
          { label: 'Offene Anfragen', value: String(openCount(catalog.data, list)), tone: 'neutral', note: `${list.length} insgesamt` },
        ]} />
      )}
      {catalog.error && <ErrorBox error={catalog.error} prefix="Wertelisten nicht geladen" />}

      {created && (
        <Notice>
          {created.text}{' '}
          <button className="font-semibold underline" onClick={() => openTopic(ctx.use_case_id, created.project, created.topic.guid)}>Anfrage öffnen</button>
        </Notice>
      )}

      {reporting && canReport && (
        <div className="rounded-md border border-gray-200 bg-white p-3">
          <ReportForm project={ctx.project_id!} catalog={catalog.data!} nodeId={ctx.node_id} ifcGlobalId={ctx.ifc_global_id}
            elementName={name} elementKind={kind} onCancel={() => setReporting(false)}
            onCreated={(topic) => {
              setReporting(false)
              setCreated({ project: ctx.project_id!, topic, text: reportFeedback(catalog.data!, topic, name) })
            }} />
        </div>
      )}
      {!ctx.project_id && <Notice tone="warning">Dieses Objekt gehört zu keinem Gebäude mit BCF-Projekt; hier sind keine Meldungen möglich.</Notice>}

      {list.length === 0 ? (
        <EmptyState title="Noch keine Wartungsanfragen.">
          {canReport ? 'Funktioniert etwas nicht, melden Sie hier die Störung.' : undefined}
        </EmptyState>
      ) : (
        <ul className="divide-y divide-gray-100 rounded-md border border-gray-200 bg-white">
          {list.map(({ use_case_id, project_id, topic, status_code }) => (
            <li key={topic.guid}>
              <button className="flex w-full flex-col gap-0.5 px-3 py-2 text-left hover:bg-primary/5" title="In bcfMaint öffnen"
                onClick={() => openTopic(use_case_id, project_id, topic.guid)}>
                <span className="flex items-start gap-2">
                  <span className="min-w-0 flex-1 font-medium text-gray-900">{topic.title}</span>
                  <span className={`shrink-0 rounded px-1.5 text-[11px] font-semibold ${statusTone(status_code)}`}>{topic.topic_status}</span>
                </span>
                <span className="text-xs text-gray-500">
                  {[topic.topic_type, topic.server_assigned_id, formatDate(topic.creation_date)].filter(Boolean).join(' · ')} ›
                </span>
              </button>
            </li>
          ))}
        </ul>
      )}

      <Disclosure summary="Technische Details">
        <Fields rows={[
          ['Knoten-ID', <span className="font-mono text-xs">{ctx.node_id}</span>],
          ['IFC-GlobalId', ctx.ifc_global_id],
          ['Klasse', ctx.classification],
          ['BCF-Projekt', ctx.project_id],
        ]} />
      </Disclosure>
    </div>
  )
}

export default function BcfMaintViewer({ selection }: ViewerProps) {
  const nodeId = (selection ?? null)?.nodeId
  const useCase = (selection ?? null)?.useCaseId
  return (
    <PluginShell>
      <ConsumptionProgressSnackbar silent />
      {nodeId ? (
        <Tickets key={`${useCase ?? ''}/${nodeId}`} nodeId={nodeId} useCase={useCase} />
      ) : (
        <EmptyState title="Kein Objekt ausgewählt.">Wählen Sie ein Bauteil, einen Raum oder eine Anlage, um Wartungsanfragen zu sehen und Störungen zu melden.</EmptyState>
      )}
    </PluginShell>
  )
}
