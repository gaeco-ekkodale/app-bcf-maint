// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

import { FormEvent, useState } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { bcfApi, type Catalog, type Topic } from '../api/bcf'
import { fileToBase64 } from '../shared/status'
import { isFault, reportPreview } from '../shared/maintenance'
import { btn } from '../shared/buttons'
import { ErrorBox, FilePicker } from '../shared/ui'

interface Props {
  project: string
  catalog: Catalog
  /** The element from the node viewer (5.1 step 1); without it the request hangs at the building. */
  nodeId?: string
  ifcGlobalId?: string
  /** Readable name of the object, and its kind ("Tür"), for the target line. */
  elementName?: string
  elementKind?: string
  onCreated?: (topic: Topic) => void
  onCancel?: () => void
  /** Show the target line (the app shows it itself above the form). */
  showTarget?: boolean
}

/**
 * Report a fault (or defect, warranty case, information) on an element (PBI 9997). Only values of the
 * project extensions can be chosen. The server creates the topic with a viewpoint referencing the
 * element (ifc_guid, or authoring_tool_id for nodes without IFC) and the optional snapshot. Before
 * sending, the form says what the report will write into the building graph.
 */
export function ReportForm({ project, catalog, nodeId, ifcGlobalId, elementName, elementKind, onCreated, onCancel, showTarget = true }: Props) {
  const ext = catalog.extensions
  const [title, setTitle] = useState('')
  const [description, setDescription] = useState('')
  const [type, setType] = useState(ext.topic_type.items.find((i) => i.failure)?.label ?? ext.topic_type.items[0]?.label ?? '')
  const [priority, setPriority] = useState(ext.priority.items.find((i) => i.code === 'normal')?.label ?? '')
  const [label, setLabel] = useState('')
  const [snapshot, setSnapshot] = useState<File | null>(null)
  const queryClient = useQueryClient()

  const report = useMutation({
    mutationFn: async () =>
      bcfApi.report(project, {
        title: title.trim(),
        description: description.trim() || undefined,
        topic_type: type,
        priority: priority || undefined,
        labels: label ? [label] : [],
        node_id: nodeId,
        ifc_guid: ifcGlobalId,
        snapshot_png_base64: snapshot ? await fileToBase64(snapshot) : undefined,
      }),
    onSuccess: (topic) => {
      void queryClient.invalidateQueries({ queryKey: ['topics'] })
      void queryClient.invalidateQueries({ queryKey: ['node-topics'] })
      setTitle('')
      setDescription('')
      setSnapshot(null)
      onCreated?.(topic)
    },
  })

  const submit = (e: FormEvent) => {
    e.preventDefault()
    if (title.trim()) report.mutate()
  }

  const fault = isFault(catalog, { topic_type: type })
  const input = 'mt-1 w-full rounded-md border border-gray-300 bg-white px-3 py-1.5 text-sm shadow-sm focus:border-primary focus:ring-2 focus:ring-primary/20 focus:outline-none'
  return (
    <form onSubmit={submit} className="space-y-3 text-sm">
      {showTarget && elementName && (
        <p className="rounded-md border border-primary/30 bg-primary/5 px-3 py-2 text-gray-700" title={ifcGlobalId ? `IFC-GlobalId ${ifcGlobalId}` : undefined}>
          Meldung an: <span className="font-semibold text-primary">{elementName}</span>
          {elementKind && elementKind !== elementName && <span className="ml-1 text-gray-500">({elementKind})</span>}
        </p>
      )}
      <label className="block">
        <span className="text-gray-700">Was ist passiert?</span>
        <input className={input} value={title} maxLength={128} required placeholder="z. B. Tür schließt nicht mehr"
          onChange={(e) => setTitle(e.target.value)} />
      </label>
      {/* Two columns at any width (the form also sits in the narrow viewer bar); the long trade names get a row of their own. */}
      <div className="grid grid-cols-2 gap-2">
        <label className="block">
          <span className="text-gray-700">{ext.topic_type.name}</span>
          <select className={input} value={type} onChange={(e) => setType(e.target.value)}>
            {ext.topic_type.items.map((i) => <option key={i.code} value={i.label}>{i.label}</option>)}
          </select>
        </label>
        <label className="block">
          <span className="text-gray-700">{ext.priority.name}</span>
          <select className={input} value={priority} onChange={(e) => setPriority(e.target.value)}>
            {ext.priority.items.map((i) => <option key={i.code} value={i.label}>{i.label}</option>)}
          </select>
        </label>
        <label className="col-span-2 block">
          <span className="text-gray-700">Gewerk</span>
          <select className={input} value={label} onChange={(e) => setLabel(e.target.value)} title={ext.topic_label.name}>
            <option value="">— keine Angabe —</option>
            {ext.topic_label.items.map((i) => <option key={i.code} value={i.label}>{i.label}</option>)}
          </select>
        </label>
      </div>
      <p className="rounded-md bg-gray-50 px-3 py-2 text-xs text-gray-600">{reportPreview(catalog, { topic_type: type, priority })}</p>
      <label className="block">
        <span className="text-gray-700">Beschreibung (optional)</span>
        <textarea className={input} rows={3} value={description} placeholder="Was genau, seit wann, wo?" onChange={(e) => setDescription(e.target.value)} />
      </label>
      <div>
        <span className="mb-1 block text-gray-700">Foto oder Bildschirmfoto (PNG, optional)</span>
        <FilePicker file={snapshot} onChange={setSnapshot} accept="image/png" label="Bild auswählen" />
      </div>
      {report.error && <ErrorBox error={report.error} prefix="Meldung nicht gespeichert" />}
      <div className="flex flex-wrap items-center gap-3 pt-1">
        <button type="submit" disabled={report.isPending || !title.trim()} className={btn.primary}>
          {report.isPending ? 'Wird gesendet…' : fault ? 'Störung melden' : 'Anfrage senden'}
        </button>
        {onCancel && <button type="button" className={btn.secondary} onClick={onCancel} disabled={report.isPending}>Abbrechen</button>}
        {!title.trim() && <span className="text-xs text-gray-500">Kurz beschreiben, was passiert ist.</span>}
      </div>
    </form>
  )
}
