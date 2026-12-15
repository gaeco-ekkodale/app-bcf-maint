// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

import { ReactNode } from 'react'
import { btn, toneClass } from './buttons'
import { friendlyError } from './labels'
import type { Fact, Tone } from './maintenance'

/** A short grey line, e.g. while nothing is selected. */
export function Hint({ children }: { children: ReactNode }) {
  return <div className="p-4 text-sm text-gray-500">{children}</div>
}

/** An empty list or view: what is missing and how to get there, optionally with the action for it. */
export function EmptyState({ title, children, action }: { title: string; children?: ReactNode; action?: ReactNode }) {
  return (
    <div className="flex flex-col items-start gap-2 p-4 text-sm">
      <p className="font-medium text-gray-800">{title}</p>
      {children && <p className="text-gray-600">{children}</p>}
      {action}
    </div>
  )
}

/** A failure in German; the service's own message stays behind "Technische Details". */
export function ErrorBox({ error, prefix }: { error: unknown; prefix?: string }) {
  const { title, detail } = friendlyError(error)
  return (
    <div className="m-3 space-y-1 rounded-md border border-red-200 bg-red-50 p-3 text-sm text-red-800" role="alert">
      <p>
        {prefix ? <span className="font-semibold">{prefix}. </span> : null}
        {title}
      </p>
      {detail && (
        <Disclosure summary="Technische Details">
          <p className="font-mono text-xs [overflow-wrap:anywhere]">{detail}</p>
        </Disclosure>
      )}
    </div>
  )
}

/** A confirmation or note in a coloured box, read out by screen readers. */
export function Notice({ tone = 'success', children }: { tone?: Tone; children: ReactNode }) {
  return (
    <div className={`rounded-md border px-3 py-2 text-sm ${toneClass[tone]}`} role="status">
      {children}
    </div>
  )
}

export function Spinner({ label = 'Lädt…' }: { label?: string }) {
  return (
    <div className="flex items-center gap-2 p-4 text-sm text-gray-500" role="status">
      <span className="h-4 w-4 animate-spin rounded-full border-2 border-gray-300 border-t-primary" />
      {label}
    </div>
  )
}

export function Section({ title, children, actions, intro }: { title: string; children: ReactNode; actions?: ReactNode; intro?: ReactNode }) {
  return (
    <section className="rounded-lg border border-gray-200 bg-white shadow-sm">
      <header className="flex flex-wrap items-center gap-2 border-b border-gray-100 px-4 py-2.5">
        <h2 className="text-sm font-semibold text-gray-800">{title}</h2>
        <div className="ml-auto flex items-center gap-2">{actions}</div>
      </header>
      <div className="p-4">
        {intro && <p className="mb-3 text-sm text-gray-600">{intro}</p>}
        {children}
      </div>
    </section>
  )
}

/** Key facts as small cards ("Zustand: Beeinträchtigt"); they wrap on narrow screens. */
export function FactCards({ facts }: { facts: Fact[] }) {
  return (
    <dl className="grid grid-cols-[repeat(auto-fill,minmax(9rem,1fr))] gap-2">
      {facts.map((f) => (
        <div key={f.label} className={`rounded-md border px-3 py-2 ${toneClass[f.tone]}`}>
          <dt className="text-xs opacity-80">{f.label}</dt>
          <dd className="text-sm font-semibold [overflow-wrap:anywhere]">{f.value}</dd>
          {f.note && <dd className="text-xs opacity-80">{f.note}</dd>}
        </div>
      ))}
    </dl>
  )
}

/** Collapsed extra content ("Technische Details"), closed by default. */
export function Disclosure({ summary, children }: { summary: string; children: ReactNode }) {
  return (
    <details className="group text-sm">
      <summary className="flex cursor-pointer list-none items-center gap-1 text-gray-500 hover:text-gray-800">
        <span className="inline-block w-3 transition-transform group-open:rotate-90" aria-hidden>▸</span>
        {summary}
      </summary>
      <div className="mt-2 pl-4">{children}</div>
    </details>
  )
}

/**
 * File selection as a real button with the chosen file name next to it (the browser's own file input is
 * plain text in the host and reads differently per browser).
 */
export function FilePicker({ file, onChange, accept, label = 'Datei auswählen' }: {
  file: File | null
  onChange: (file: File | null) => void
  accept?: string
  label?: string
}) {
  return (
    <div className="flex min-w-0 flex-wrap items-center gap-2">
      <label className={`${btn.secondary} focus-within:ring-2 focus-within:ring-primary/40 focus-within:ring-offset-1`}>
        <span aria-hidden>📎</span>
        {label}
        <input type="file" accept={accept} className="sr-only"
          onChange={(e) => { onChange(e.target.files?.[0] ?? null); e.target.value = '' }} />
      </label>
      {file ? (
        <span className="inline-flex min-w-0 items-center gap-1 rounded-md bg-gray-100 px-2 py-1 text-xs text-gray-800">
          <span className="truncate font-medium">{file.name}</span>
          <button type="button" aria-label="Datei entfernen" onClick={() => onChange(null)}
            className="ml-1 rounded px-1 text-gray-500 hover:bg-gray-200 hover:text-gray-900">✕</button>
        </span>
      ) : <span className="text-xs text-gray-500">Keine Datei ausgewählt</span>}
    </div>
  )
}

/** Label/value rows; on narrow screens the label sits above its value. */
export function Fields({ rows }: { rows: [string, ReactNode][] }) {
  return (
    <dl className="grid grid-cols-1 gap-x-4 gap-y-1.5 text-sm sm:grid-cols-[minmax(7rem,max-content)_minmax(0,1fr)]">
      {rows.map(([label, value]) => (
        <div key={label} className="contents">
          <dt className="text-gray-500">{label}</dt>
          <dd className="mb-1 text-gray-900 [overflow-wrap:anywhere] sm:mb-0">{value ?? '—'}</dd>
        </div>
      ))}
    </dl>
  )
}
