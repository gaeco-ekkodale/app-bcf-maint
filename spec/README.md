# Pinned specifications

bcfMaint implements **BCF API 3.0** and **OpenCDE Foundation API 1.1**. The files here are the
contract; server stubs, models and contract tests are derived from them.

| File | Source | Pin |
| --- | --- | --- |
| `bcf-api-3.0.openapi.json` | SwaggerHub `buildingSMART/BCF/3.0` (`https://api.swaggerhub.com/apis/buildingSMART/BCF/3.0`), downloaded 2026-11-08, reformatted (indent 2) | sha256 `3e73b56f21edd1e3ce241d2086c4c1fcc0663d6ca5cb8585b3760e7d0b8f5f48` |
| `foundation-api-1.0.openapi.json` | SwaggerHub `buildingSMART/Foundation/1.0`, downloaded 2026-11-08 (no 1.1 on SwaggerHub) | sha256 `762f1f9e8e0f14b9a33209bcdd1a09a55106234a4cae4b75da4439eed582d058` |
| `bcf-api-3.0-schemas/` | GitHub `buildingSMART/BCF-API`, branch `release_3_0`, commit `701e5ceb3548b2feec73f4ec56f5a1d6112bd16f` (2023-10-23), folder `Schemas` | commit |
| `foundation-api-1.1-schemas/` | GitHub `buildingSMART/foundation-API`, commit `2c552eae435d575f1df7c11ff9ea19e3d2a324ce` (2024-11-04, Version 1.1), folder `schemas` | commit |

BCF-XML 3.0/2.1 (import/export) follows GitHub `buildingSMART/BCF-XML`, branch `release_3_0`, commit
`bc48611d0d7a1587f028a2b69677a1aafd5cd0a8`.

## Regenerating the stubs

```
cd Server && dotnet tool restore && cd ..
python -I tools/generate_api_stubs.py
```

The script checks the sha256 pins first and refuses to run when a file changed; update the pin in
`tools/generate_api_stubs.py` and this table deliberately. Output:
`Server/Api/Bcf/Generated/BcfApi.g.cs` and `FoundationApi.g.cs` (abstract ASP.NET Core controllers +
System.Text.Json models, NSwag 14.6.3). The controllers in `Server/Api/Bcf/Controllers` derive from
them; a regeneration that changes a signature breaks the build there, which is intended.

## Foundation 1.1 compared with the 1.0 OpenAPI

SwaggerHub only carries Foundation 1.0. 1.1 (README of the GitHub repository) differs in:

| Topic | 1.1 | bcfMaint |
| --- | --- | --- |
| Base path | `/foundation/1.1/...` | Routes accept `/foundation/1.0/...` and `/foundation/1.1/...` |
| Versions | `GET /foundation/versions` lists every API incl. `api_base_url`; always served at that path | Lists `foundation 1.1` and `bcf 3.0` with their absolute base URLs |
| Paging, sorting, filtering | OData v4 (`$filter`, `$orderby`, `$top`, `$skip`) | Implemented for topics, comments and events |
| Error body | `{ "message": "..." }` | All 4xx/5xx of the BCF and Foundation routes |
| Conflict | `409` on POST with an existing GUID | Topics, comments, viewpoints, document references, documents |
| TLS | ≥ 1.2 | Terminated by the stack ingress (Traefik) |

## Errata of the SwaggerHub BCF 3.0 file

| Location | SwaggerHub | Correct (GitHub schema `topic_GET.json`) | Handling |
| --- | --- | --- | --- |
| `topic_GET.properties` | `server_assigend_id` | `server_assigned_id` (also in the file's own `required` list and examples) | Fixed by `tools/generate_api_stubs.py` |
| `bim_snippet.is_external` | `string` | `boolean` (`bim_snippet.json`) | Fixed by `tools/generate_api_stubs.py` |

Optional properties are omitted instead of written as `null`: the GitHub schemas declare several of
them (`authorization`, `modified_date`, ...) without `null` in their type. The contract tests
(`Server/Api.Tests/Contract`) validate every response against the GitHub schemas.
