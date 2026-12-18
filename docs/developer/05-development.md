# Development

Starting the app next to the local platform with `start.bat`: [README](../../README.md#develop-locally).

## Server alone

```bash
cd Server/Api && dotnet run --launch-profile http        # http://localhost:5720
dotnet test Gaeco.BcfMaint.sln                           # from the repository root
```

`appsettings.Development.json` uses the client `app-bcf-maint` with its local dev secret, Kafka on
`localhost:9092`, Keycloak on `localhost:9345`, S3 on `localhost:8333` and the database on
`localhost:5489`. The compose database is published on 5488: to use it, set `Database__Port=5488`.
Migrations run at startup; a new one:
`cd Server && dotnet tool restore && dotnet ef migrations add <Name> -p Infrastructure -s Api -o Migrations`.

The `Gaeco.*` packages come from the gaeco feed (GitHub Packages, token with `read:packages`) in
`_docker/nuget.config`: the Docker build gets it as the secret `nugetconfig`, a local restore with
`dotnet restore --configfile _docker/nuget.config`.

## Client alone

```bash
cd Client
cp .env.example .env       # VITE_API_URL=http://localhost:5720
npm install
npm run dev                # standalone on http://localhost:3200
npm run build && npm run lint && npm test
```

With `VITE_KEYCLOAK_AUTHORITY` empty the standalone app runs without sign-in, against a server started
with `ASPNETCORE_ENVIRONMENT=Development` and `Keycloak__RequireAuthentication=false`.

## Tests and tools

| Path | What |
|---|---|
| `Server/Api.Tests` | unit tests; integration tests against an in-memory host (maintenance flow, assigned use cases, BCF-XML, concurrency); contract tests: every OpenAPI operation, responses validated against the JSON schemas in `spec/` |
| `testdata/` | BCF-XML 3.0 and 2.1 samples, one invalid file per rejection rule, and the same cases for the API (`bcf-samples.json`); written by `python -I tools/make_testdata.py` |
| `_docker/demo/` | the demo seed of `start.bat demo` (`seed.py`, `requests.bcfzip` written by `tools/make_testdata.py`, `bcfmaint-accessrights.json`) |
| `tools/seed-bcfmaint.py` | `python -I tools/seed-bcfmaint.py [rights] [verify]`: Write class rules for the group Admin in use case `Demo` on every class bcfMaint writes; `verify` lists what the Access and Instance services know of the models |
| `tools/e2e_local.py` | end-to-end run against the local platform with the demo data (Medical Clinic): Foundation, fault report, acceptance, withdrawal, BCF-XML import, re-sent outbox. Reporting done needs a user with the role `bcf-provider` in `BCFMAINT_E2E_PROVIDER_USER` and `BCFMAINT_E2E_PROVIDER_PASSWORD` |
| `tools/generate_api_stubs.py` | the server stubs from `spec/`: [../../spec/README.md](../../spec/README.md) |
| `tools/generate_ontology.py`, `tools/MontBcfGuideline/` | the models in `_docker/gaeco/`: [../../ontology/README.md](../../ontology/README.md) |

## Troubleshooting

- **A request does not appear in the graph**: the batch was rejected (see the plugin **Event Router**;
  usually the use case lacks Write on a class bcfMaint writes), or it is held because the use case is no
  longer assigned (`outbox.held` in `GET /api/status`).
- **`503` from `/api/use-cases`**: the server has not yet read which use cases are assigned to it.
- **`/api/status` says `degraded`**: the projection or the outbox has an error, or a partition hangs on
  a faulty message; operators see the details, the errors are in the log.
