// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

import { api } from './client'

/** BCF API 3.0 models as the server answers (snake_case, optional fields omitted). */
export interface Project {
  project_id: string
  name: string
  authorization?: { project_actions?: string[] }
}

export interface Topic {
  guid: string
  server_assigned_id: string
  topic_type?: string
  topic_status?: string
  title: string
  priority?: string
  labels?: string[]
  creation_date: string
  creation_author: string
  modified_date?: string
  modified_author?: string
  assigned_to?: string
  stage?: string
  description?: string
  due_date?: string
  reference_links?: string[]
  authorization?: { topic_actions?: string[]; topic_status?: string[] }
}

export interface Comment {
  guid: string
  date: string
  author: string
  comment: string
  viewpoint_guid?: string
  modified_date?: string
}

export interface Viewpoint {
  guid: string
  index?: number
  snapshot?: { snapshot_type: 'png' | 'jpg' }
}

export interface Document {
  guid: string
  filename: string
}

export interface DocumentReference {
  guid: string
  document_guid?: string
  url?: string
  description?: string
}

export interface TopicEvent {
  topic_guid: string
  date: string
  author: string
  actions: { type: string; value?: string }[]
}

export interface Extensions {
  topic_type: string[]
  topic_status: string[]
  topic_label: string[]
  priority: string[]
  stage: string[]
  users: string[]
  project_actions?: string[]
  topic_actions?: string[]
  comment_actions?: string[]
}

export interface CatalogItem {
  code: string
  label: string
  description?: string
  /** topic_type: a fault, creates a failure event and state (BR-10). */
  failure?: boolean
  /** topic_type: acceptance creates the order (not for information, A6). */
  creates_order?: boolean
  open?: boolean
  initial?: boolean
  /** priority: a fault with it fails the object instead of degrading it. */
  failed_state?: boolean
}

export interface Catalog {
  version: string
  role: 'operator' | 'provider' | 'reporter'
  user: { id: string; name?: string; role: string }
  extensions: Record<'topic_type' | 'topic_status' | 'topic_label' | 'stage' | 'priority', { name: string; items: CatalogItem[] }>
  roles: Record<string, { name: string; statuses: string[]; project_actions?: string[] }>
}

/** A use case assigned to bcfMaint; `name` is missing while the service does not know it yet. */
export interface UseCase {
  id: string
  name?: string
}

export interface NodeContext {
  node_id: string
  name?: string
  classification: string
  ifc_global_id?: string
  project_id?: string
  project_name?: string
  use_case_id: string
}

export interface NodeTicket {
  use_case_id: string
  project_id: string
  topic: Topic
  status_code?: string
  target_resolution?: string
}

export interface ImportReport {
  version: string
  imported: number
  skipped: number
  rejected: number
  topics: { guid: string; title?: string; result: string; message?: string }[]
}

export interface FaultReport {
  title: string
  description?: string
  topic_type?: string
  labels?: string[]
  priority?: string
  stage?: string
  node_id?: string
  ifc_guid?: string
  snapshot_png_base64?: string
}

const bcf = (path: string) => `/bcf/3.0${path}`
const enc = encodeURIComponent
const inUseCase = (useCase?: string) => (useCase ? `?use_case=${enc(useCase)}` : '')

export const bcfApi = {
  /** The use cases assigned to bcfMaint: the only ones it shows and writes to. */
  useCases: () => api.get<UseCase[]>('/api/use-cases'),
  /** The projects (one per building) of an assigned use case. */
  projects: (useCase: string) => api.get<Project[]>(`/api/use-cases/${enc(useCase)}/projects`),
  extensions: (project: string) => api.get<Extensions>(bcf(`/projects/${project}/extensions`)),
  topics: (project: string, filter?: string) =>
    api.get<Topic[]>(bcf(`/projects/${project}/topics?includeAuthorization=true&$orderby=creation_date desc${filter ? `&$filter=${enc(filter)}` : ''}`)),
  topic: (project: string, topic: string) => api.get<Topic>(bcf(`/projects/${project}/topics/${topic}?includeAuthorization=true`)),
  comments: (project: string, topic: string) => api.get<Comment[]>(bcf(`/projects/${project}/topics/${topic}/comments`)),
  addComment: (project: string, topic: string, comment: string) =>
    api.post<Comment>(bcf(`/projects/${project}/topics/${topic}/comments`), { comment }),
  viewpoints: (project: string, topic: string) => api.get<Viewpoint[]>(bcf(`/projects/${project}/topics/${topic}/viewpoints`)),
  snapshot: (project: string, topic: string, viewpoint: string) =>
    api.blob(bcf(`/projects/${project}/topics/${topic}/viewpoints/${viewpoint}/snapshot`)),
  documents: (project: string, topic: string) => api.get<Document[]>(bcf(`/projects/${project}/topics/${topic}/documents`)),
  documentReferences: (project: string, topic: string) =>
    api.get<DocumentReference[]>(bcf(`/projects/${project}/topics/${topic}/document_references`)),
  events: (project: string, topic: string) => api.get<TopicEvent[]>(bcf(`/projects/${project}/topics/${topic}/events?$orderby=date desc`)),

  /** Proof upload (9.5): the document plus a document reference by document_guid. */
  uploadProof: async (project: string, topic: string, file: File, description: string) => {
    const form = new FormData()
    form.append('file', file, file.name)
    const document = await api.postForm<Document>(bcf(`/projects/${project}/topics/${topic}/documents`), form)
    await api.post<DocumentReference>(bcf(`/projects/${project}/topics/${topic}/document_references`), {
      document_guid: document.guid,
      description,
    })
    return document
  },

  catalog: () => api.get<Catalog>('/api/catalog'),
  elements: (project: string, q: string) => api.get<NodeContext[]>(`/api/projects/${project}/elements?q=${enc(q)}`),
  nodeContext: (node: string, useCase?: string) => api.get<NodeContext>(`/api/nodes/${node}/context${inUseCase(useCase)}`),
  nodeTopics: (node: string, useCase?: string) => api.get<NodeTicket[]>(`/api/nodes/${node}/topics${inUseCase(useCase)}`),
  report: (project: string, report: FaultReport) => api.post<Topic>(`/api/projects/${project}/reports`, report),
  setStatus: (project: string, topic: string, topic_status: string, comment?: string) =>
    api.post<Topic>(`/api/projects/${project}/topics/${topic}/status`, { topic_status, comment }),
  documentUrl: (project: string, document: string) =>
    api.get<{ url: string; expires_at: string }>(`/api/projects/${project}/documents/${document}/url`),
  importXml: (project: string, file: File) => {
    const form = new FormData()
    form.append('file', file, file.name)
    return api.postForm<ImportReport>(`/api/projects/${project}/bcfxml`, form)
  },
  exportXml: (project: string, version: '3.0' | '2.1') => api.blob(`/api/projects/${project}/bcfxml?version=${version}`),
}
