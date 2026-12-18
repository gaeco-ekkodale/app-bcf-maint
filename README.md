<div align="center">
  <img src="https://raw.githubusercontent.com/gaeco-ekkodale/.github/main/assets/gaeco_logo_horizontal_color.png" width="200" alt="gaeco logo">

  # app-bcf-maint

  <em>BCF server of the gaeco platform for maintenance requests, linked to the elements of the building graph.</em>

  [![License](https://img.shields.io/badge/license-fair--code-blue.svg)](LICENSE.md)
  [![Version](https://img.shields.io/github/v/release/gaeco-ekkodale/app-bcf-maint)](../../releases)

  [gaeco-ekkodale Organization](https://github.com/gaeco-ekkodale) · [All Repos](https://github.com/orgs/gaeco-ekkodale/repositories)
</div>

---

gaeco (Graphs for Architecture, Engineering, Construction, Operations) is an event-driven microservice platform for BIM data management. It translates external building-industry standards (IFC, IBPDI, Brick Schema, ASHRAE 223 and others) into a shared, versioned classification and relationship model (Guideline + Ontology) and exposes consistent, graph-based building data (Instance) across use cases and departments — without forcing every consumer onto one rigid schema. Built for organizations managing building/portfolio data across disconnected departmental systems (construction, facilities management, leasing, accounting) that need automatic, reliable data propagation instead of manual, error-prone hand-offs.

> This project is licensed under the [Source Available](LICENSE.md). Source code is viewable and usable; commercial use is restricted.

# bcfMaint

bcfMaint is a BCF server for maintenance requests. It implements **BCF API 3.0** and **OpenCDE
Foundation API 1.1**, so external BCF clients can connect to it, and brings its own App and Viewer
into the gaeco shell. A BCF topic is a request to maintain an element and the channel for reporting
back, not the maintenance itself. The content of a request stays in the BCF server; bcfMaint writes
what it states about the building into the graph (BLINK with IOF Maintenance):

| Event on the topic | Effect in the graph |
|---|---|
| Topic created | link node `mont:BcfTopicReference` with `mont:isAbout` to the element |
| Fault reported | `maint:FailureEvent` and the state `FailedState` or `DegradedState` |
| Accepted | `IfcTask` and `IfcProjectOrder` (`maint:MaintenanceWorkOrderRecord`), `blink:requests` |
| Done (with proof) | `maint:MaintenanceActivity`, `blink:realizedBy`, the proof document, possibly `OperatingState` |
| Withdrawn | `IfcTask` and `IfcProjectOrder` cancelled; nothing is deleted |

## Run it

bcfMaint is an app of the gaeco platform: the AppOrchestrator installs it as a package, and it needs
the platform running. Start with the [gaeco quick start](https://github.com/gaeco-ekkodale/gaeco). After
the install an admin assigns use cases to bcfMaint (Platform Config) and gives them Write on the
classes bcfMaint writes (Access rights). External BCF clients connect to `https://bcfmaint.api.<DOMAIN>`
(`/foundation/versions`).

## Develop locally

With the gaeco platform running locally (PlatformConfig Server in local mode), from the repository root:

| Command | Effect |
|---|---|
| `start.bat 1 [channel]` | starts the app from images without a build, uploads the models |
| `start.bat 2` | builds the images from the local source, starts the app, uploads the models |
| `start.bat 3` | builds the images only |
| `start.bat nobuild` | mode 1 with the tags in `_docker/.env` |
| `start.bat models` | only uploads the models (`_docker/gaeco/`) |
| `start.bat demo` | demo data: rights of the group Admin and seven requests in the demo use case |

`start.bat demo` takes the stack's values from the `.env` of the gaeco repository and the helper
`gaeco_demo` from its `demodata/lib`: set `GAECO_EXT_DIR` to the gaeco repository (default `../gaeco`,
then `../gaeco-ext`).

The channel picks the images of mode 1: `1` latest-dev, `2` latest-test, `3` latest, `4` the tags in
`_docker/.env`. Missing arguments are asked for; modes 1 and 2 offer a clean start that deletes the
app's data. A missing `_docker/.env` is created from `.env.example`. Before the first build copy
`_docker/nuget.config.example` to `_docker/nuget.config` and paste a GitHub token with `read:packages` (the
`Gaeco.*` packages come from GitHub Packages).

The app is `_docker/docker-compose.yml` plus `_docker/docker-compose.override.yml` (local ports, build
from source). It stores files in the platform's S3 storage (`gaeco-s3`).

| Service | Local address |
|---|---|
| `bcf-maint-server` | http://localhost:5720 |
| `bcf-maint-client` (App) | http://localhost:3200 |
| `bcf-maint-viewer` (Viewer) | – |
| `bcf-maint-postgres` | localhost:5488 |

Tests: `dotnet test Gaeco.BcfMaint.sln`; `cd Client && npm test`. Server or client alone, configuration
and tools: [docs/developer/05-development.md](docs/developer/05-development.md).

## Documentation

| | |
|---|---|
| [docs/user/](docs/user/README.md) | Reporting a fault, accepting a request, reporting it done; BCF exchange |
| [docs/developer/](docs/developer/README.md) | Architecture, data flow, outbox, use cases, APIs, storage, configuration, development, roles |
| [ontology/README.md](ontology/README.md) | The maintenance model (BLINK, IOF Maintenance), the catalog and the generators |
| [spec/README.md](spec/README.md) | The pinned BCF and Foundation specifications and the generated stubs |
| [_docker/README.md](_docker/README.md) | The package, as the App Registry shows it |

How to write a gaeco app: [modules guide](https://github.com/gaeco-ekkodale/gaeco/tree/main/docs/developer/modules).
