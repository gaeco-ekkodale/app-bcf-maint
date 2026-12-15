# bcfMaint for developers

bcfMaint is a gaeco app: a .NET BCF server (BCF API 3.0, Foundation API 1.1, app API) with a React app
and viewer, which writes what maintenance requests state about the building into the gaeco graph. The
graph model and its design: [../../ontology/README.md](../../ontology/README.md); the specifications and
how the API stubs are generated: [../../spec/README.md](../../spec/README.md). The platform rules for
apps (identity, inbox, reading, rights, UI) are in the
[modules guide](https://github.com/gaeco-ekkodale/gaeco/tree/main/docs/developer/modules).

## Pages

- [Architecture](01-architecture.md): parts, data flow, source of truth, the platform behaviour the app relies on
- [Interfaces](02-interfaces.md): outbox, use cases, reading and writing the graph, BCF and Foundation APIs, app API, BCF-XML
- [Data model](03-data-model.md): the graph model and the database and file storage
- [Configuration](04-configuration.md): environment variables and package variables
- [Development](05-development.md): server and client alone, tests, tools, troubleshooting
- [Roles and status](06-roles-and-status.md): how the role is chosen, status rules, concurrency
