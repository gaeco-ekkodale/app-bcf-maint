// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

import { FormEvent, useEffect, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { bcfApi, type Catalog, type Viewpoint } from '../api/bcf'
import { formatDate, statusTone } from '../shared/status'
import { className, eventText, nodeIdOf, objectName } from '../shared/labels'
import {
  actionHint,
  graphFacts,
  isFault,
  statusActions,
  statusFeedback,
  statusHistory,
  statusOf,
  waitingFor,
  workflowSteps,
  type StatusAction,
} from '../shared/maintenance'
import { btn, toneClass } from '../shared/buttons'
import { Disclosure, ErrorBox, FactCards, Fields, FilePicker, Notice, Section, Spinner } from '../shared/ui'

/**
 * A request (PBI 9998), content first: what happened at which object, and what it changed there in the
 * building graph (state, order, maintenance activity). Below it the one next step the user's role can
 * take - accept, or report done with a proof (BR-08) - with its effect as confirmation; rejection and
 * withdrawal ask inline for a reason, stored as comment (BR-09). The flow, proofs, pictures, comments
 * and history follow; ids and links sit behind "Technische Details".
 */
export function TopicDetail({ useCase, project, topic: topicId, catalog }: { useCase: string; project: string; topic: string; catalog: Catalog }) {
  const queryClient = useQueryClient()
  const topic = useQuery({ queryKey: ['topic', project, topicId], queryFn: () => bcfApi.topic(project, topicId) })
  const comments = useQuery({ queryKey: ['comments', project, topicId], queryFn: () => bcfApi.comments(project, topicId) })
  const viewpoints = useQuery({ queryKey: ['viewpoints', project, topicId], queryFn: () => bcfApi.viewpoints(project, topicId) })
  const documents = useQuery({ queryKey: ['documents', project, topicId], queryFn: () => bcfApi.documents(project, topicId) })
  const events = useQuery({ queryKey: ['events', project, topicId], queryFn: () => bcfApi.events(project, topicId) })
  const nodeId = topic.data ? nodeIdOf(topic.data) : undefined
  const target = useQuery({
    queryKey: ['node-context', nodeId, useCase],
    queryFn: () => bcfApi.nodeContext(nodeId!, useCase),
    enabled: !!nodeId,
    retry: false,
  })
  const targetName = target.data ? objectName(target.data) : undefined

  const [comment, setComment] = useState('')
  const [proof, setProof] = useState<File | null>(null)
  const [confirming, setConfirming] = useState<StatusAction | null>(null)
  const [reason, setReason] = useState('')
  const [feedback, setFeedback] = useState<string>()

  const refresh = () => {
    for (const key of ['topic', 'comments', 'documents', 'events']) void queryClient.invalidateQueries({ queryKey: [key, project, topicId] })
    void queryClient.invalidateQueries({ queryKey: ['topics'] })
    void queryClient.invalidateQueries({ queryKey: ['node-topics'] })
  }

  const addComment = useMutation({ mutationFn: () => bcfApi.addComment(project, topicId, comment.trim()), onSuccess: () => { setComment(''); refresh() } })
  const changeStatus = useMutation({
    mutationFn: async ({ action, file, why }: { action: StatusAction; file?: File | null; why?: string; before: Map<string, string | undefined> }) => {
      // Done needs the proof first (BR-08): one step for the user, two calls for the service.
      if (file) await bcfApi.uploadProof(project, topicId, file, 'Nachweis der Durchführung')
      return bcfApi.setStatus(project, topicId, action.label, why?.trim() || undefined)
    },
    onSuccess: (updated, { before }) => {
      setFeedback(statusFeedback(catalog, updated, before, targetName))
      setProof(null)
      setReason('')
      setConfirming(null)
      refresh()
    },
    // A proof may have been uploaded before the status change failed.
    onError: refresh,
  })

  if (topic.isLoading) return <Spinner label="Anfrage wird geladen…" />
  if (topic.error) return <ErrorBox error={topic.error} prefix="Anfrage nicht geladen" />
  const t = topic.data!
  const code = statusOf(catalog, t)
  const history = statusHistory(catalog, t, events.data)
  const targetKind = target.data ? className(target.data.classification) : undefined
  const { primary, secondary } = statusActions(catalog, t)
  const proofs = documents.data ?? []
  const final = code === 'rejected' || code === 'withdrawn' || code === 'closed'

  const run = (action: StatusAction) => {
    setFeedback(undefined)
    if (action.needsReason) {
      setConfirming(action)
      return
    }
    changeStatus.mutate({ action, file: action.withProof ? proof : undefined, before: history })
  }

  const meta = [t.topic_type, t.priority && `Priorität ${t.priority}`, t.labels?.length ? t.labels.join(', ') : undefined, t.assigned_to && `zuständig: ${t.assigned_to}`]
    .filter(Boolean)
    .join(' · ')

  return (
    <div className="space-y-4">
      <section className="rounded-lg border border-gray-200 bg-white px-4 py-3 shadow-sm">
        <div className="flex flex-wrap items-start gap-3">
          <div className="min-w-0 flex-1">
            <h2 className="text-lg font-semibold text-gray-900">{t.title}</h2>
            <p className="text-sm text-gray-600">
              {targetName ? (
                <>an <span className="font-medium text-gray-900">{targetName}</span>{targetKind && targetKind !== targetName ? ` (${targetKind})` : ''} · </>
              ) : null}
              gemeldet {formatDate(t.creation_date)} von {t.creation_author}
            </p>
            {meta && <p className="text-sm text-gray-500">{meta}</p>}
          </div>
          <span className={`rounded px-2 py-0.5 text-xs font-semibold ${statusTone(code)}`}>{t.topic_status}</span>
        </div>
        {t.description && <p className="mt-2 whitespace-pre-wrap text-sm text-gray-800">{t.description}</p>}
        <h3 className="mt-4 mb-2 text-xs font-semibold uppercase tracking-wide text-gray-500">Am Objekt im Gebäudegraph</h3>
        <FactCards facts={graphFacts(catalog, t, history)} />
      </section>

      <Section title="Nächster Schritt">
        <div className="space-y-3 text-sm">
          {feedback && <Notice>{feedback}</Notice>}
          {final && !feedback && <Notice tone="neutral">{statusFeedback(catalog, t, history, targetName)}</Notice>}

          {primary?.withProof ? (
            <div className="space-y-2 rounded-md border border-dashed border-gray-300 p-3">
              <p className="font-medium text-gray-900">Durchführung zurückmelden</p>
              <p className="text-xs text-gray-600">{actionHint(catalog, t, 'done')}</p>
              {proofs.length > 0 && (
                <p className="text-xs text-gray-600">Nachweis vorhanden: <span className="font-medium">{proofs[proofs.length - 1].filename}</span> – eine weitere Datei ist optional.</p>
              )}
              <div className="flex flex-wrap items-center gap-3">
                <FilePicker file={proof} onChange={setProof} label="Nachweis auswählen" />
                <button className={btn.primary} disabled={(!proof && proofs.length === 0) || changeStatus.isPending} onClick={() => run(primary)}>
                  {changeStatus.isPending ? 'Wird gemeldet…' : primary.verb}
                </button>
              </div>
            </div>
          ) : primary ? (
            <div className="flex flex-wrap items-center gap-3">
              <button className={btn.primary} disabled={changeStatus.isPending} onClick={() => run(primary)}>
                {changeStatus.isPending ? 'Wird gespeichert…' : primary.verb}
              </button>
              <span className="text-xs text-gray-600">{actionHint(catalog, t, primary.code)}</span>
            </div>
          ) : (
            !final && <p className="text-gray-600">{waitingFor(catalog, t)}</p>
          )}

          {secondary.length > 0 && !confirming && (
            <div className="flex flex-wrap items-center gap-2">
              <span className="text-xs text-gray-500">Weitere Möglichkeiten:</span>
              {secondary.map((action) => (
                <button key={action.code} className={btn.small} disabled={changeStatus.isPending} title={actionHint(catalog, t, action.code)}
                  onClick={() => run(action)}>
                  {action.verb}{action.needsReason ? '…' : ''}
                </button>
              ))}
            </div>
          )}

          {confirming && (
            <form
              className="space-y-2 rounded-md border border-red-200 bg-red-50 p-3 text-red-900"
              role="alertdialog"
              aria-label={`Anfrage: ${confirming.verb}`}
              onKeyDown={(e) => { if (e.key === 'Escape' && !changeStatus.isPending) setConfirming(null) }}
              onSubmit={(e: FormEvent) => {
                e.preventDefault()
                if (reason.trim()) changeStatus.mutate({ action: confirming, why: reason, before: history })
              }}
            >
              <p className="font-medium">Anfrage wirklich {confirming.verb.toLowerCase()}?</p>
              <p className="text-xs">{actionHint(catalog, t, confirming.code)}</p>
              <input className="w-full rounded border border-red-200 bg-white px-2 py-1 text-gray-900" autoFocus maxLength={1024}
                placeholder="Begründung (Pflicht)" value={reason} onChange={(e) => setReason(e.target.value)} />
              <div className="flex flex-wrap gap-2">
                <button type="button" className={btn.secondary} disabled={changeStatus.isPending} onClick={() => setConfirming(null)}>Abbrechen</button>
                <button type="submit" className={btn.danger} disabled={!reason.trim() || changeStatus.isPending}>
                  {changeStatus.isPending ? 'Wird gespeichert…' : confirming.verb}
                </button>
              </div>
            </form>
          )}

          {changeStatus.error && <ErrorBox error={changeStatus.error} prefix="Status nicht geändert" />}
        </div>
      </Section>

      <Section title="Ablauf" intro="Jeder Schritt ändert das Objekt im Gebäudegraph. bcfMaint schreibt diese Änderungen automatisch.">
        <ol className="grid grid-cols-[repeat(auto-fit,minmax(13rem,1fr))] gap-2">
          {workflowSteps(catalog, t, history, targetName).map((step, i) => (
            <li key={step.code}
              className={`rounded-md border p-3 text-sm ${step.state === 'done' ? toneClass.success : step.state === 'current' ? toneClass.info : 'border-gray-200 bg-white text-gray-500'} ${step.state === 'skipped' ? 'opacity-60' : ''}`}>
              <div className="flex flex-wrap items-center gap-x-2 font-semibold">
                <span className="flex h-5 w-5 shrink-0 items-center justify-center rounded-full border border-current text-[11px]" aria-hidden>
                  {step.state === 'done' ? '✓' : i + 1}
                </span>
                {step.title}
                <span className="ml-auto text-xs font-normal">
                  {step.state === 'done' ? formatDate(step.date) : step.state === 'current' ? 'als Nächstes' : step.state === 'skipped' ? 'entfällt' : ''}
                </span>
              </div>
              <p className="mt-1 text-xs opacity-80">{step.state === 'done' ? 'Im Gebäudegraph:' : 'Danach im Gebäudegraph:'}</p>
              <ul className="list-disc pl-4 text-xs">
                {step.effects.map((effect) => <li key={effect}>{effect}</li>)}
              </ul>
            </li>
          ))}
        </ol>
      </Section>

      <Section title="Nachweise">
        {proofs.length ? (
          <ul className="flex flex-wrap gap-2 text-sm">
            {proofs.map((d) => <ProofLink key={d.guid} project={project} document={d.guid} filename={d.filename} />)}
          </ul>
        ) : (
          <p className="text-sm text-gray-500">Noch kein Nachweis. Er kommt mit der Rückmeldung der Durchführung.</p>
        )}
      </Section>

      <Section title="Bilder zur Meldung">
        <Pictures project={project} topic={topicId} viewpoints={viewpoints.data} />
      </Section>

      <Section title="Kommentare">
        {comments.data?.length ? (
          <ul className="mb-3 space-y-2 text-sm">
            {comments.data.map((c) => (
              <li key={c.guid} className="rounded bg-gray-50 p-2">
                <div className="text-xs text-gray-500">{c.author} · {formatDate(c.date)}</div>
                <div className="whitespace-pre-wrap">{c.comment}</div>
              </li>
            ))}
          </ul>
        ) : (
          <p className="mb-3 text-sm text-gray-500">Noch keine Kommentare.</p>
        )}
        <form className="flex flex-wrap gap-2" onSubmit={(e: FormEvent) => { e.preventDefault(); if (comment.trim()) addComment.mutate() }}>
          <input className="min-w-0 flex-1 rounded border border-gray-300 px-2 py-1 text-sm" value={comment} maxLength={1024}
            placeholder="Kommentar schreiben" aria-label="Kommentar" onChange={(e) => setComment(e.target.value)} />
          <button className={btn.primary} disabled={!comment.trim() || addComment.isPending}>Senden</button>
        </form>
        {addComment.error && <ErrorBox error={addComment.error} prefix="Kommentar nicht gespeichert" />}
      </Section>

      <Section title="Verlauf">
        <ul className="space-y-1 text-xs text-gray-600">
          {events.data?.map((e, i) => (
            <li key={i}>{formatDate(e.date)} · {e.author}: {eventText(e)}</li>
          ))}
        </ul>
      </Section>

      <div className="px-1 pb-2">
        <Disclosure summary="Technische Details">
          <Fields rows={[
            ['BCF-Nummer', t.server_assigned_id],
            ['Topic-GUID', <span className="font-mono text-xs">{t.guid}</span>],
            ['BCF-Projekt', <span className="font-mono text-xs">{project}</span>],
            ['Phase', t.stage],
            ['Objekt-Knoten', nodeId ? <span className="font-mono text-xs">{nodeId}</span> : 'aus der BCF-Ansicht (IFC-GlobalId)'],
            ['IFC-GlobalId', target.data?.ifc_global_id],
            ['Verweise', t.reference_links?.length ? t.reference_links.join(', ') : undefined],
            ['Ansichten', viewpoints.data?.length ? <span className="font-mono text-xs">{viewpoints.data.map((v) => v.guid).join(', ')}</span> : undefined],
            ['Graph-Wirkung', isFault(catalog, t) ? 'Störung: Ausfallereignis und Zustand nach IOF-Maint' : 'keine Zustandsänderung'],
          ]} />
        </Disclosure>
      </div>
    </div>
  )
}

/**
 * Download of a proof: the presigned URL of gaeco-s3 (valid for a short time, fetched on click) answers
 * as attachment under the file name, so the browser saves the file instead of showing it.
 */
function ProofLink({ project, document, filename }: { project: string; document: string; filename: string }) {
  const [error, setError] = useState<unknown>(null)
  const [busy, setBusy] = useState(false)
  const download = async () => {
    setError(null)
    setBusy(true)
    try {
      window.open((await bcfApi.documentUrl(project, document)).url, '_blank', 'noopener,noreferrer')
    } catch (e) {
      setError(e)
    } finally {
      setBusy(false)
    }
  }
  return (
    <li>
      <button className={btn.secondary} title={`Nachweis herunterladen: ${filename}`} disabled={busy} onClick={() => void download()}>
        <span aria-hidden>⬇</span> {filename} herunterladen
      </button>
      {!!error && <ErrorBox error={error} prefix="Nachweis nicht heruntergeladen" />}
    </li>
  )
}

/** The snapshots of the viewpoints; a viewpoint without one still carries the element for BCF programs. */
function Pictures({ project, topic, viewpoints }: { project: string; topic: string; viewpoints?: Viewpoint[] }) {
  if (!viewpoints) return <Spinner />
  const withPicture = viewpoints.filter((v) => v.snapshot)
  if (withPicture.length === 0)
    return (
      <p className="text-sm text-gray-500">
        {viewpoints.length
          ? 'Kein Bild. Die Meldung enthält eine BCF-Ansicht mit dem Bauteilbezug, die andere BCF-Programme öffnen können.'
          : 'Kein Bild zur Meldung.'}
      </p>
    )
  return (
    <div className="flex flex-wrap gap-3">
      {withPicture.map((v) => <Snapshot key={v.guid} project={project} topic={topic} viewpoint={v} />)}
    </div>
  )
}

function Snapshot({ project, topic, viewpoint }: { project: string; topic: string; viewpoint: Viewpoint }) {
  const [url, setUrl] = useState<string>()
  useEffect(() => {
    let objectUrl: string | undefined
    bcfApi.snapshot(project, topic, viewpoint.guid).then((blob) => { objectUrl = URL.createObjectURL(blob); setUrl(objectUrl) }).catch(() => undefined)
    return () => { if (objectUrl) URL.revokeObjectURL(objectUrl) }
  }, [project, topic, viewpoint])
  return (
    <figure className="w-48 rounded border border-gray-200 bg-white p-1 text-xs text-gray-500">
      {url ? <img src={url} alt="Bild zur Meldung" className="h-32 w-full object-contain" /> : <div className="flex h-32 items-center justify-center">Bild lädt…</div>}
    </figure>
  )
}
