# Architecture

## Parts

| Part | Path | What | Compose service | Local port |
|---|---|---|---|---|
| Server | `Server/` | .NET 10: BCF API 3.0 (`/bcf/3.0/…`), Foundation 1.1 (`/foundation/…`), app API (`/api/…`), outbox to the inbox, graph through `Gaeco.Graph.Projection`, progress hub `/hubs/progress` | `bcf-maint-server` | 5720 |
| App (MFE) | `Client/` | React, Module Federation, module `BcfMaintApp` (menu entry "bcfMaint") | `bcf-maint-client` | 3200 |
| Viewer (MFE) | `Client/` (same image) | module `BcfMaintViewer`, the viewer "Tickets" | `bcf-maint-viewer` | – |
| Database | – | PostgreSQL 18 | `bcf-maint-postgres` | 5488 |
| Files | – | the platform's S3 storage `gaeco-s3`, bucket `bcfmaint` (created on start): snapshots, bitmaps, documents, BIM snippets | – | 8333 |

Server projects: `Api` (BCF and Foundation controllers on generated stubs in `Bcf/Generated`, app
controller, services, outbox, consumers, progress hub), `Domain` (BCF model, catalog, graph
vocabulary), `Events` (events read from Kafka), `Infrastructure` (`BcfMaintDbContext`, migrations),
`Api.Tests`. The server image embeds `ontology/mont-bcf-catalog.json`; its Docker context is the
repository root.

The viewer "Tickets" is registered for every IFC class, `ibpdi:Building` and the ASHRAE 223P classes
(label `app.mfe.viewer.classifications`).

## Data flow

```text
BCF client / App ──HTTP──▶ bcf-maint-server ──(transaction)──▶ Postgres: topic … + outbox_message
                                  │                                       │ woken after the commit
                                  │                  OutboxDispatcher (one change batch per change, one Kafka transaction)
                                  ▼                                       ▼
                              gaeco-s3            ekkodale.gaeco.graph.inbox.app-bcf-maint ─▶ Event Router
                                                                                              │
bcf-maint-server ◀── Gaeco.Graph.Projection ◀── ekkodale.gaeco.graph.public.{useCaseId}.current ◀┘
                 ◀── IfcFileConsumer ◀── ekkodale.gaeco.app-ifc-importer.public.files
```

**Source of truth**: content, status, comments, viewpoints and documents are in the BCF server; the
graph holds only the link node, the order, the executed maintenance and the states. No persons in the
graph: user names stay in the BCF server's database. Outbox, use cases, reading and writing:
[Interfaces](02-interfaces.md).

## Platform behaviour the app relies on

| Behaviour | How bcfMaint handles it |
|---|---|
| The Instance service reads ontology ranges only as IRIs | no `owl:unionOf` ranges |
| The Instance service rejects reclassifying a node | multiple typing as `rdfs:subClassOf` |
