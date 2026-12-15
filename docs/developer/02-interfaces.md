# Interfaces

## Graph and Kafka

- **Outbox**: graph changes are stored in the same transaction as the BCF change (`outbox_message`).
  After the commit the DbContext wakes the dispatcher; it sends each change as a change batch
  (`Mode: Changes`, `BatchCompleted` last) in one Kafka transaction (transactional id
  `app-bcf-maint.outbox`), with CloudEvents headers and the user's `sub` as `Actor`, in id order. If
  Kafka is down the queue waits and retries after 1, 2, 4 … 60 s; when idle nothing runs. Every node id
  is a UUIDv5 over the topic GUID and the node's role (namespace `6b2f4e1a-9c3d-5e7f-8a1b-2c4d6e8f0a13`),
  so sending again is an upsert. Whether a batch was applied shows in its `BatchApplied` (`batch_id` in
  `outbox_message`); rejections are shown in the Event Router.
- **Use cases**: bcfMaint works in the use cases an admin assigns to it in Platform Config; the
  assignment is the Kafka read right on their state topics. `Gaeco.Graph.Projection` (tables `graph_*`)
  reads exactly those (`IGraphProjectionProgress.Current.UseCases`), `Gaeco.UseCase.Projection`
  (tables `usecase_*`) gives their names. A BCF project belongs to one building in one use case and is
  named after both, e.g. `Building (Use case)`, since BCF clients know no use cases; its topics read and
  write the graph of that use case. Projects of other use cases do not exist (`404`); until the
  assignment is known the server answers `503`. A use case whose state topic the client no longer sees
  is hidden and treated as not assigned; its graph rows, projects and topics stay and come back once it
  is visible again. Graph rows are deleted only when the use case is deleted.
- **Reading**: the active nodes and visible relations of the project's use case.
- **Writing**: before saving, the server checks that the use case is assigned (`409` otherwise). The
  dispatcher sends only once the assignment is known. It holds back the batches of a use case no longer
  assigned, without stopping those of other use cases: assigned again, they go out in order; when the
  use case is deleted, the use case cleanup of `Gaeco.UseCase.Projection` drops them (`last_error` in
  `outbox_message`). `GET /api/status` counts them as `outbox.held`.
- **Element reference**: `ifc_guid` of the viewpoint components → `global_id` in the projection; without
  IFC, `authoring_tool_id` = the gaeco node id; else `reference_links`; else the building, with a
  warning. A viewpoint added later moves a building link to the element.
- **IFC files**: `IfcFileConsumer` (group `app-bcf-maint.ifc`, table `ifc_file`) reads the IFC
  importer's file topic for every use case; a project serves those of its use case as BCF
  `files_information`.

## APIs

- **BCF API 3.0** under `/bcf/3.0/…` and **Foundation 1.1** under `/foundation/…`: the full
  specifications, see [../../spec/README.md](../../spec/README.md). Optional fields are left out rather
  than sent as `null`. `DELETE` on a topic only marks it and cancels the order; nothing is deleted.
- **External BCF clients** sign in with the public Keycloak client `app-bcf-maint-bcf-client`
  (authorization code, `Keycloak__BcfClientId`). The labels do not create it: it needs the redirect URIs
  of the BCF clients and an audience mapper for `app-bcf-maint`. No dynamic client registration.
- **App API** (`/api`, JWT bearer):

| Method | Route | Purpose |
|---|---|---|
| GET | `/use-cases` | the use cases assigned to bcfMaint, by name (`503` until known) |
| GET | `/use-cases/{useCaseId}/projects` | the BCF projects (buildings) of an assigned use case |
| GET | `/projects/by-building/{buildingNodeId}` | the project of a building |
| GET | `/projects/{projectId}/elements?q=` | elements, spaces and systems of the project's building (at most 50) |
| GET | `/nodes/{nodeId}/context` | the node, its IFC GlobalId and the BCF project of its building |
| GET | `/nodes/{nodeId}/topics` | the requests linked to a graph node |
| POST | `/projects/{projectId}/reports` | a report from the App or the Viewer: topic, viewpoint and graph link in one transaction |
| POST | `/projects/{projectId}/topics/{topicId}/status` | status change, e.g. withdrawal with a reason, or done after the proof upload |
| POST / GET | `/projects/{projectId}/bcfxml` | BCF-XML import (multipart `file` or the raw .bcfzip) / export (`?version=3.0` or `2.1`) |
| GET | `/projects/{projectId}/documents/{documentId}/url` | a presigned download URL for a document |
| GET | `/catalog` | the catalog with its codes |
| GET | `/status` | `{"status": "ok" \| "degraded"}`; counts, partitions and error texts only for operators |

Outside `/api`: `/health` and `/hubs/progress` (anonymous).

## BCF-XML

BCF-XML 3.0 and 2.1 with BimZen.Bcf.Core. Not part of the round trip: viewpoint lines and bitmaps,
BIM snippets, document references and documents. A report without a camera gets a neutral camera, so
the viewpoint with its `ifc_guid` stays valid BCF.
