// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

import { useEffect, useMemo, useState } from 'react'
import { useMutation, useQuery } from '@tanstack/react-query'
import { useSearchParams } from 'react-router-dom'
import { bcfApi, type Catalog, type NodeContext, type Topic, type UseCase } from './api/bcf'
import { API_BASE } from './api/client'
import { ReportForm } from './components/ReportForm'
import { TopicDetail } from './components/TopicDetail'
import { PluginShell } from './shared/PluginShell'
import type { PluginProps, Selection } from './shared/pluginProps'
import ConsumptionProgressSnackbar from './features/ConsumptionProgress/ConsumptionProgressSnackbar'
import { notify } from './features/progress/progressBoard'
// The exposed module brings its styles itself: main.tsx (with index.css) only runs standalone.
import './index.css'
import { formatDate, statusCode, statusTone, topicFilter } from './shared/status'
import { className, importResultText, objectName } from './shared/labels'
import { importRoles, mayImport, reportFeedback, roleSummary } from './shared/maintenance'
import { btn } from './shared/buttons'
import { Disclosure, EmptyState, ErrorBox, Fields, FilePicker, Hint, Notice, Section, Spinner } from './shared/ui'

type Tab = 'topics' | 'report' | 'extensions' | 'bcfxml'

const nameOfUseCase = (useCase: UseCase) => useCase.name ?? `Use Case ${useCase.id.slice(0, 8)}`

/**
 * Menu entry bcfMaint (PBI 9998): requests per use case and building (one BCF project each) with filters,
 * detail with status workflow, a report form, BCF-XML import/export (PBI 9993) and the value lists of the
 * project extensions for administrators (PBI 9986). The use case is one of those assigned to bcfMaint:
 * chosen by the user, or the only one. Deep link: ?use_case=<id>&project=<id>&topic=<guid> (used by the
 * viewer Tickets). The element picked for a new report becomes the host's selection, so its viewers show it.
 */
function App({ select }: Pick<PluginProps, 'select'>) {
  const [params, setParams] = useSearchParams()
  const useCases = useQuery({ queryKey: ['use-cases'], queryFn: bcfApi.useCases })
  const assigned = useCases.data ?? []
  const chosen = params.get('use_case') ?? undefined
  const useCase = assigned.length === 1 ? assigned[0].id : assigned.find((u) => u.id === chosen)?.id
  const projects = useQuery({ queryKey: ['projects', useCase], queryFn: () => bcfApi.projects(useCase!), enabled: !!useCase })
  const catalog = useQuery({ queryKey: ['catalog'], queryFn: bcfApi.catalog })
  const requested = params.get('project')
  const project = projects.data?.find((p) => p.project_id === requested)?.project_id ?? projects.data?.[0]?.project_id
  const selected = params.get('topic') ?? undefined
  const [tab, setTab] = useState<Tab>('topics')
  const [notice, setNotice] = useState<string>()

  const set = (changes: Record<string, string | undefined>) => {
    const next = new URLSearchParams(params)
    for (const [key, value] of Object.entries(changes)) {
      if (value) next.set(key, value)
      else next.delete(key)
    }
    setParams(next, { replace: true })
  }

  const chooseUseCase = (next: string) => {
    setNotice(undefined)
    set({ use_case: next, project: undefined, topic: undefined })
  }

  if (useCases.isLoading || projects.isLoading || catalog.isLoading) return <Spinner label="bcfMaint wird geladen…" />
  if (useCases.error) return <ErrorBox error={useCases.error} prefix="Use Cases nicht geladen" />
  if (projects.error) return <ErrorBox error={projects.error} prefix="Gebäude nicht geladen" />
  if (catalog.error) return <ErrorBox error={catalog.error} prefix="Wertelisten nicht geladen" />
  if (assigned.length === 0)
    return (
      <EmptyState title="bcfMaint ist keinem Use Case zugeordnet.">
        Ein Administrator ordnet bcfMaint in der Plattform-Konfiguration Use Cases zu; deren Gebäude erscheinen dann hier.
      </EmptyState>
    )
  if (!useCase)
    return (
      <EmptyState title="Use Case wählen" action={<UseCasePicker useCases={assigned} onChange={chooseUseCase} />}>
        bcfMaint ist mehreren Use Cases zugeordnet. Wählen Sie, in welchem Sie Wartungsanfragen sehen und melden.
      </EmptyState>
    )
  if (!project)
    return (
      <EmptyState title="Noch kein Gebäude vorhanden."
        action={assigned.length > 1 ? <UseCasePicker useCases={assigned} value={useCase} onChange={chooseUseCase} /> : undefined}>
        Sobald ein Gebäude im Gebäudegraph dieses Use Case liegt, legt bcfMaint dafür ein BCF-Projekt an; dann lassen sich hier Störungen melden.
      </EmptyState>
    )

  const cat = catalog.data!
  const tabs: [Tab, string][] = [['topics', 'Anfragen'], ['report', 'Neue Meldung'], ['bcfxml', 'BCF-Austausch']]
  if (cat.role === 'operator') tabs.push(['extensions', 'Wertelisten'])
  const show = (next: Tab) => {
    setNotice(undefined)
    setTab(next)
  }

  return (
    <div className="flex h-full flex-col">
      <header className="border-b border-gray-200 bg-white px-4 pt-3 shadow-sm">
        <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
          <h1 className="text-lg font-semibold text-gray-900">
            bcfMaint <span className="font-normal text-gray-500">· Wartungsanfragen</span>
          </h1>
          {assigned.length > 1 && <UseCasePicker useCases={assigned} value={useCase} onChange={chooseUseCase} />}
          <label className="flex items-center gap-2 text-sm text-gray-600">
            Gebäude
            <select className="min-w-0 max-w-full rounded-md border border-gray-300 bg-white px-3 py-1.5 text-sm font-medium text-gray-900 shadow-sm focus:border-primary focus:ring-2 focus:ring-primary/20 focus:outline-none sm:min-w-64"
              value={project} onChange={(e) => { setNotice(undefined); set({ project: e.target.value, topic: undefined }) }}>
              {projects.data!.map((p) => <option key={p.project_id} value={p.project_id}>{p.name}</option>)}
            </select>
          </label>
          <span className="ml-auto rounded-full bg-gray-100 px-3 py-1 text-xs text-gray-700" title={roleSummary(cat)}>
            {cat.user.name ?? cat.user.id} · Rolle <span className="font-semibold">{cat.roles[cat.role]?.name ?? cat.role}</span>
          </span>
        </div>
        <p className="mt-1 max-w-4xl text-sm text-gray-600">
          Störungen und Mängel an Bauteilen als Wartungsanfragen: gespeichert im BCF-Format, dem offenen buildingSMART-Standard für
          bauteilbezogene Meldungen, und im Gebäudegraph mit dem Bauteil verknüpft. Annahme und Durchführung erscheinen dort als
          Wartungsauftrag und Wartungsmaßnahme.
        </p>
        <nav className="mt-3 flex gap-1 overflow-x-auto overflow-y-hidden" role="tablist">
          {tabs.map(([key, label]) => (
            <button key={key} role="tab" aria-selected={tab === key} onClick={() => show(key)}
              className={`-mb-px shrink-0 rounded-t-md border border-b-2 px-4 py-2 text-sm font-medium transition-colors ${tab === key
                ? 'border-gray-200 border-b-primary bg-white text-primary'
                : 'border-transparent text-gray-600 hover:border-gray-200 hover:bg-gray-50 hover:text-gray-900'}`}>
              {label}
            </button>
          ))}
        </nav>
      </header>
      <div className="flex-1 overflow-auto p-4">
        {tab === 'topics' && (
          <Topics useCase={useCase} project={project} catalog={cat} selected={selected} notice={notice} onNew={() => show('report')}
            onSelect={(topic) => { if (topic !== selected) setNotice(undefined); set({ topic }) }} />
        )}
        {tab === 'report' && (
          <NewReport project={project} catalog={cat} select={select} onCreated={(topic, target) => {
            const text = reportFeedback(cat, topic, target)
            notify({ severity: 'success', title: 'Meldung angelegt', detail: text })
            setTab('topics')
            set({ topic: topic.guid })
            setNotice(text)
          }} />
        )}
        {tab === 'extensions' && <ExtensionsView project={project} catalog={cat} />}
        {tab === 'bcfxml' && (
          <BcfXml project={project} canImport={mayImport(cat, projects.data!.find((p) => p.project_id === project))} importers={importRoles(cat)} />
        )}
      </div>
    </div>
  )
}

/** The use cases assigned to bcfMaint; shown only when there is more than one to choose from. */
function UseCasePicker({ useCases, value, onChange }: { useCases: UseCase[]; value?: string; onChange: (useCase: string) => void }) {
  return (
    <label className="flex items-center gap-2 text-sm text-gray-600">
      Use Case
      <select className="min-w-0 max-w-full rounded-md border border-gray-300 bg-white px-3 py-1.5 text-sm font-medium text-gray-900 shadow-sm focus:border-primary focus:ring-2 focus:ring-primary/20 focus:outline-none"
        value={value ?? ''} onChange={(e) => onChange(e.target.value)}>
        {!value && <option value="" disabled>Bitte wählen</option>}
        {useCases.map((u) => <option key={u.id} value={u.id}>{nameOfUseCase(u)}</option>)}
      </select>
    </label>
  )
}

function Topics({ useCase, project, catalog, selected, notice, onSelect, onNew }: {
  useCase: string
  project: string
  catalog: Catalog
  selected?: string
  notice?: string
  onSelect: (topic?: string) => void
  onNew: () => void
}) {
  const [status, setStatus] = useState('')
  const [type, setType] = useState('')
  const [label, setLabel] = useState('')
  const filter = useMemo(() => topicFilter(status, type, label), [status, type, label])
  const topics = useQuery({ queryKey: ['topics', project, filter], queryFn: () => bcfApi.topics(project, filter) })
  const ext = catalog.extensions
  const select = 'min-w-0 rounded border border-gray-300 bg-white px-2 py-1 text-sm'

  useEffect(() => {
    if (!selected && topics.data?.length) onSelect(topics.data[0].guid)
  }, [selected, topics.data, onSelect])

  const reset = () => { setStatus(''); setType(''); setLabel('') }

  return (
    <div className="flex flex-col gap-3 md:h-full">
      <p className="text-sm text-gray-600">
        Alle Wartungsanfragen dieses Gebäudes. Wählen Sie eine Anfrage: rechts sehen Sie, was sie am Objekt im Gebäudegraph
        geändert hat, und den nächsten Schritt.
      </p>
      {notice && <Notice>{notice}</Notice>}
      <div className="grid min-h-0 flex-1 grid-cols-1 gap-4 md:grid-cols-[minmax(18rem,26rem)_1fr]">
        <div className="flex min-h-0 flex-col gap-2">
          <div className="flex flex-wrap gap-2">
            <select className={select} aria-label="Nach Status filtern" value={status} onChange={(e) => setStatus(e.target.value)}>
              <option value="">Alle Status</option>{ext.topic_status.items.map((i) => <option key={i.code}>{i.label}</option>)}
            </select>
            <select className={select} aria-label="Nach Anfrageart filtern" value={type} onChange={(e) => setType(e.target.value)}>
              <option value="">Alle Anfragearten</option>{ext.topic_type.items.map((i) => <option key={i.code}>{i.label}</option>)}
            </select>
            <select className={select} aria-label="Nach Gewerk filtern" value={label} onChange={(e) => setLabel(e.target.value)}>
              <option value="">Alle Gewerke</option>{ext.topic_label.items.map((i) => <option key={i.code}>{i.label}</option>)}
            </select>
          </div>
          {topics.error && <ErrorBox error={topics.error} prefix="Anfragen nicht geladen" />}
          <div className="max-h-[50vh] min-h-0 flex-1 overflow-auto rounded-md border border-gray-200 bg-white md:max-h-none">
            {topics.isLoading && <Spinner label="Anfragen werden geladen…" />}
            {topics.data?.length === 0 && (filter ? (
              <EmptyState title="Keine Anfragen mit diesen Filtern." action={<button className={btn.small} onClick={reset}>Filter zurücksetzen</button>} />
            ) : (
              <EmptyState title="Noch keine Anfragen für dieses Gebäude."
                action={<button className={btn.primary} onClick={onNew}>Neue Meldung</button>}>
                Am schnellsten geht es im Node-Viewer: Bauteil auswählen, Tab „Tickets“, „Störung melden“.
              </EmptyState>
            ))}
            <ul>
              {topics.data?.map((t) => (
                <li key={t.guid}>
                  <button onClick={() => onSelect(t.guid)}
                    aria-current={selected === t.guid}
                    className={`flex w-full flex-col gap-0.5 border-b border-l-4 border-b-gray-100 px-3 py-2 text-left text-sm ${selected === t.guid ? 'border-l-primary bg-primary/5' : 'border-l-transparent hover:bg-gray-50'}`}>
                    <span className="flex items-start gap-2">
                      <span className="min-w-0 flex-1 font-medium text-gray-900">{t.title}</span>
                      <span className={`shrink-0 rounded px-1.5 text-[11px] font-semibold ${statusTone(statusCode(catalog, t.topic_status))}`}>{t.topic_status}</span>
                    </span>
                    <span className="text-xs text-gray-500">
                      {[t.topic_type, t.labels?.join(', '), t.server_assigned_id, formatDate(t.creation_date)].filter(Boolean).join(' · ')}
                    </span>
                  </button>
                </li>
              ))}
            </ul>
          </div>
        </div>
        <div className="min-h-0 md:overflow-auto">
          {selected ? <TopicDetail key={selected} useCase={useCase} project={project} topic={selected} catalog={catalog} /> : <Hint>Links eine Anfrage wählen.</Hint>}
        </div>
      </div>
    </div>
  )
}

/**
 * New request from the app (PBI 9997): pick the element, space or system of the building - the same
 * report as from the node viewer tab Tickets. Without a pick the request hangs at the building (E3).
 */
function NewReport({ project, catalog, select, onCreated }: {
  project: string
  catalog: Catalog
  select?: (selection: Selection | null, options?: { showViewers?: boolean }) => void
  onCreated: (topic: Topic, target?: string) => void
}) {
  const [query, setQuery] = useState('')
  const [element, setPicked] = useState<NodeContext | null>(null)
  const setElement = (picked: NodeContext | null) => {
    setPicked(picked)
    if (picked) select?.({ nodeId: picked.node_id, classification: picked.classification, useCaseId: picked.use_case_id })
  }
  const elements = useQuery({ queryKey: ['elements', project, query], queryFn: () => bcfApi.elements(project, query) })
  const name = element ? objectName(element) : 'Ganzes Gebäude'
  const kind = element ? className(element.classification) : undefined
  return (
    <div className="space-y-3">
      <p className="text-sm text-gray-600">
        Melden Sie eine Störung oder einen Mangel an einem Bauteil, einem Raum oder einer Anlage dieses Gebäudes. Im Node-Viewer geht
        es direkt am gewählten Bauteil (Tab „Tickets“).
      </p>
      <div className="grid gap-4 lg:grid-cols-[minmax(18rem,24rem)_1fr]">
        <Section title="1. Objekt wählen">
          <input className="mb-2 w-full rounded border border-gray-300 px-2 py-1 text-sm" aria-label="Objekt suchen"
            placeholder="Suchen: Name, IFC-Klasse (z. B. Door) oder GlobalId" value={query} onChange={(e) => setQuery(e.target.value)} />
          {elements.error && <ErrorBox error={elements.error} prefix="Objekte nicht geladen" />}
          <ul className="max-h-[60vh] space-y-1 overflow-auto text-sm">
            <li>
              <PickButton active={element === null} onClick={() => setElement(null)} title="Ganzes Gebäude" subtitle="ohne Bauteilbezug" />
            </li>
            {elements.isLoading && <li><Spinner label="Objekte werden geladen…" /></li>}
            {elements.data?.length === 0 && query.trim() && <li className="p-2 text-gray-500">Nichts gefunden für „{query.trim()}“.</li>}
            {elements.data?.map((e) => (
              <li key={e.node_id}>
                <PickButton active={element?.node_id === e.node_id} onClick={() => setElement(e)} title={objectName(e)}
                  subtitle={className(e.classification)} tooltip={e.ifc_global_id ? `IFC-GlobalId ${e.ifc_global_id}` : undefined} />
              </li>
            ))}
          </ul>
        </Section>
        <Section title="2. Störung beschreiben">
          <div className="mb-4 flex flex-wrap items-center gap-x-3 gap-y-1 rounded-md border border-primary/30 bg-primary/5 px-3 py-2 text-sm">
            <span className="text-gray-600">Meldung an:</span>
            <span className="font-semibold text-primary">{name}</span>
            {kind && kind !== name && <span className="text-xs text-gray-600">{kind}</span>}
            {element && <button className={`ml-auto ${btn.small}`} onClick={() => setElement(null)}>Auswahl aufheben</button>}
          </div>
          <ReportForm key={element?.node_id ?? 'building'} project={project} catalog={catalog} nodeId={element?.node_id}
            ifcGlobalId={element?.ifc_global_id} elementName={name} elementKind={kind}
            onCreated={(t) => onCreated(t, element ? name : undefined)} showTarget={false} />
        </Section>
      </div>
    </div>
  )
}

function PickButton({ active, onClick, title, subtitle, tooltip }: { active: boolean; onClick: () => void; title: string; subtitle: string; tooltip?: string }) {
  return (
    <button aria-pressed={active} onClick={onClick} title={tooltip}
      className={`flex w-full items-center gap-2 rounded-md border px-3 py-2 text-left ${active ? 'border-primary bg-primary/5 ring-1 ring-primary' : 'border-gray-200 hover:border-gray-300 hover:bg-gray-50'}`}>
      <span className={`flex h-4 w-4 shrink-0 items-center justify-center rounded-full border text-[10px] ${active ? 'border-primary bg-primary text-white' : 'border-gray-300'}`}>{active ? '✓' : ''}</span>
      <span className="flex min-w-0 flex-col">
        <span className={`truncate ${active ? 'font-semibold text-primary' : 'text-gray-900'}`}>{title}</span>
        <span className="truncate text-xs text-gray-500">{subtitle}</span>
      </span>
    </button>
  )
}

/** The value lists of the project extensions, as the bcfMaint guideline defines them (BR-14, PBI 9986). */
function ExtensionsView({ project, catalog }: { project: string; catalog: Catalog }) {
  const extensions = useQuery({ queryKey: ['extensions', project], queryFn: () => bcfApi.extensions(project) })
  return (
    <div className="space-y-4">
      <p className="max-w-4xl text-sm text-gray-600">
        Diese Werte gelten für alle Wartungsanfragen – in bcfMaint und in jedem angebundenen BCF-Programm. Sie kommen aus der
        bcfMaint-Guideline (Version {catalog.version}) und ändern sich mit einem neuen Release, nicht hier.
      </p>
      <div className="grid gap-4 lg:grid-cols-2">
        {Object.entries(catalog.extensions).map(([key, list]) => (
          <Section key={key} title={list.name}>
            <ul className="divide-y divide-gray-100 text-sm">
              {list.items.map((i) => (
                <li key={i.code} className="flex items-baseline gap-3 py-1" title={i.description}>
                  <span className="min-w-0 flex-1">{i.label}</span>
                  <span className="font-mono text-xs text-gray-400">{i.code}</span>
                </li>
              ))}
            </ul>
          </Section>
        ))}
      </div>
      <Disclosure summary="Technische Details: BCF-Extensions und Berechtigungen Ihrer Rolle">
        {extensions.error && <ErrorBox error={extensions.error} />}
        {extensions.data && (
          <Fields rows={[
            ['project_actions', extensions.data.project_actions?.join(', ')],
            ['topic_actions', extensions.data.topic_actions?.join(', ')],
            ['comment_actions', extensions.data.comment_actions?.join(', ')],
            ['topic_status', extensions.data.topic_status.join(', ')],
            ['Quelle', 'ontology/mont-bcf-catalog.json (die BCF API hat keinen Schreibendpunkt für Extensions)'],
          ]} />
        )}
      </Disclosure>
    </div>
  )
}

/** BCF-XML import (operators only: the file sets statuses and authors) and export for everybody (PBI 9993). */
function BcfXml({ project, canImport, importers }: { project: string; canImport: boolean; importers: string }) {
  const [file, setFile] = useState<File | null>(null)
  const importXml = useMutation({ mutationFn: () => bcfApi.importXml(project, file!) })
  const exportXml = useMutation({
    mutationFn: async (version: '3.0' | '2.1') => {
      const blob = await bcfApi.exportXml(project, version)
      const a = document.createElement('a')
      a.href = URL.createObjectURL(blob)
      a.download = `bcfmaint-${version}.bcfzip`
      a.click()
      setTimeout(() => URL.revokeObjectURL(a.href), 60_000)
    },
  })
  const base = API_BASE || window.location.origin
  const report = importXml.data
  const notImported = report?.topics.filter((t) => t.result !== 'imported') ?? []
  return (
    <div className="space-y-4">
      <p className="max-w-4xl text-sm text-gray-600">
        Wartungsanfragen mit anderen BCF-Programmen austauschen, etwa Mängellisten aus Planung und Abnahme. BCF-Programme können sich
        auch direkt mit dem BCF-Server von bcfMaint verbinden.
      </p>
      <div className="grid gap-4 lg:grid-cols-2">
        <Section title="BCF-Datei importieren"
          intro="Importierte Anfragen werden wie Meldungen behandelt: Sie hängen im Gebäudegraph am Bauteil mit derselben IFC-GlobalId, Störungen setzen dort den Zustand.">
          {canImport ? (
            <div className="flex flex-wrap items-center gap-3 text-sm">
              <FilePicker file={file} onChange={setFile} accept=".bcf,.bcfzip,.zip" label="BCF-Datei auswählen" />
              <button disabled={!file || importXml.isPending} onClick={() => importXml.mutate()} className={btn.primary}>
                {importXml.isPending ? 'Importiert…' : 'Importieren'}
              </button>
            </div>
          ) : (
            <Notice tone="neutral">
              Import nur für {importers}: Eine BCF-Datei bringt eigene Status und Autoren mit. Exportieren können alle.
            </Notice>
          )}
          {importXml.error && <ErrorBox error={importXml.error} prefix="Import fehlgeschlagen" />}
          {report && (
            <div className="mt-3 space-y-2">
              <Notice tone={report.rejected ? 'warning' : 'success'}>
                BCF {report.version}: {report.imported} Anfrage{report.imported === 1 ? '' : 'n'} importiert, {report.skipped} übersprungen
                (schon vorhanden), {report.rejected} abgelehnt.
              </Notice>
              {notImported.length > 0 && (
                <Disclosure summary="Details zu nicht importierten Anfragen">
                  <ul className="space-y-1 text-xs">
                    {notImported.map((t) => (
                      <li key={t.guid}><span className="font-semibold">{t.title ?? t.guid}</span>: {importResultText(t.result)}{t.message ? ` – ${t.message}` : ''}</li>
                    ))}
                  </ul>
                </Disclosure>
              )}
            </div>
          )}
        </Section>
        <Section title="BCF-Datei exportieren" intro="Alle Anfragen dieses Gebäudes als BCF-Datei (.bcfzip), z. B. für Planer oder ein CAFM-System.">
          <div className="flex flex-wrap gap-2 text-sm">
            <button className={btn.secondary} disabled={exportXml.isPending} onClick={() => exportXml.mutate('3.0')}><span aria-hidden>⬇</span> BCF 3.0 herunterladen</button>
            <button className={btn.secondary} disabled={exportXml.isPending} onClick={() => exportXml.mutate('2.1')}><span aria-hidden>⬇</span> BCF 2.1 (ältere Programme)</button>
          </div>
          {exportXml.error && <ErrorBox error={exportXml.error} prefix="Export fehlgeschlagen" />}
        </Section>
      </div>
      <Disclosure summary="Technische Details: Anbindung externer BCF-Programme">
        <Fields rows={[
          ['Foundation API 1.1', <span className="font-mono text-xs">{`${base}/foundation/versions`}</span>],
          ['BCF API 3.0', <span className="font-mono text-xs">{`${base}/bcf/3.0`}</span>],
          ['Anmeldung', 'OAuth2 über die Keycloak-Anmeldung der Plattform'],
        ]} />
      </Disclosure>
    </div>
  )
}

export default function BcfMaintApp({ select }: PluginProps) {
  return (
    <PluginShell>
      <App select={select} />
      <ConsumptionProgressSnackbar />
    </PluginShell>
  )
}
