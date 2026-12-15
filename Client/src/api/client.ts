// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

/** A failed request; `detail` is what the service said (ProblemDetails, a text, ...). */
export class ApiError extends Error {
  constructor(
    public status: number,
    public detail: unknown,
  ) {
    super(describe(status, detail))
  }
}

function describe(status: number, detail: unknown): string {
  if (typeof detail === 'string' && detail.trim()) return detail
  if (detail && typeof detail === 'object') {
    const d = detail as Record<string, unknown>
    // Foundation error format { message } and ASP.NET ProblemDetails
    for (const key of ['detail', 'message', 'title', 'error']) {
      if (typeof d[key] === 'string' && (d[key] as string).trim()) return d[key] as string
    }
    if (d.errors && typeof d.errors === 'object') {
      const messages = Object.values(d.errors as Record<string, unknown>).flat()
      if (messages.length) return messages.map(String).join(' ')
    }
  }
  return `HTTP ${status}`
}

// Base URL of the bcfMaint service, injected at container start (see env.d.ts).
export const API_BASE = (import.meta.env.VITE_API_URL ?? '').replace(/\/+$/, '')

// The access token of the signed-in user. The host hands it over through react-oidc-context;
// PluginShell keeps this in sync, so the request helpers need no React context.
let accessToken: string | undefined

export function setAccessToken(token: string | undefined) {
  accessToken = token
}

export function authHeaders(): Record<string, string> {
  return accessToken ? { Authorization: `Bearer ${accessToken}` } : {}
}

/** Absolute URL for an API path; absolute URLs are passed through. */
export function apiUrl(path: string): string {
  if (/^https?:\/\//i.test(path)) return path
  return `${API_BASE}${path.startsWith('/') ? '' : '/'}${path}`
}

async function request<T>(path: string, options: RequestInit = {}): Promise<T> {
  const headers: Record<string, string> = {
    Accept: 'application/json',
    ...(options.body && !(options.body instanceof FormData)
      ? { 'Content-Type': 'application/json' }
      : {}),
    ...authHeaders(),
    ...(options.headers as Record<string, string> | undefined),
  }

  const res = await fetch(apiUrl(path), { ...options, headers })

  if (res.status === 204) return undefined as T
  if (!res.ok) {
    const text = await res.text().catch(() => '')
    let body: unknown = text
    try {
      body = text ? JSON.parse(text) : undefined
    } catch {
      // plain text error
    }
    throw new ApiError(res.status, body)
  }
  return res.json() as Promise<T>
}

export const api = {
  get: <T>(path: string) => request<T>(path),
  post: <T>(path: string, body: unknown) => request<T>(path, { method: 'POST', body: JSON.stringify(body) }),
  postForm: <T>(path: string, form: FormData) => request<T>(path, { method: 'POST', body: form }),
  put: <T>(path: string, body: unknown) => request<T>(path, { method: 'PUT', body: JSON.stringify(body) }),
  delete: <T>(path: string) => request<T>(path, { method: 'DELETE' }),
  /** Binary download with the bearer token (snapshots, BCF-XML export, documents). */
  blob: async (path: string): Promise<Blob> => {
    const res = await fetch(apiUrl(path), { headers: authHeaders() })
    if (!res.ok) throw new ApiError(res.status, await res.text().catch(() => ''))
    return res.blob()
  },
}
