# Configuration

## Server environment

Set by `_docker/docker-compose.yml` (defaults from `appsettings.json`):

| Variable | Default | Note |
|---|---|---|
| `KEYCLOAK_CLIENT_ID`, `KEYCLOAK_CLIENT_SECRET` | – (required) | the client `app-bcf-maint`: Kafka login and the audience of user tokens |
| `Kafka__Address`, `Kafka__TokenEndpoint` | `gaeco-broker:29092`, Keycloak in the network | from `KAFKA_ADDRESS`, `KEYCLOAK_URL` |
| `Keycloak__ServerUrl`, `Keycloak__Realm`, `Keycloak__Authority` | see `appsettings.json` | where the metadata is fetched from, and the issuer accepted |
| `Keycloak__RequireAuthentication` | `true` | `false` lets every endpoint run anonymously (local only) |
| `Keycloak__BcfClientId` | `app-bcf-maint-bcf-client` | the public client of external BCF clients |
| `Database__Host`, `__Port`, `__Name`, `__User`, `__Password` | `bcf-maint-postgres`, 5432, `bcfmaint` | |
| `ObjectStorage__ServiceUrl`, `__PublicUrl`, `__AccessKey`, `__SecretKey` | `http://gaeco-s3:8333` | from `S3_ADDRESS`, `BCFMAINT_S3_PUBLIC_ADDRESS`, `S3_ACCESS_KEY`, `S3_SECRET_KEY`; bucket `bcfmaint` |
| `Bcf__PublicBaseUrl` | from the request | the server's public address: `api_base_url` in `/foundation/versions` and on the link nodes |
| `Bcf__DefaultRole` | `reporter` | from `BCFMAINT_DEFAULT_ROLE`: the role of a user without a bcfMaint client role (`operator`, `provider`, `reporter`) |
| `Bcf__IdPrefix` | `BCF` | prefix of `server_assigned_id` |
| `Maintenance__OrderWriter` | `BcfMaint` | from `BCFMAINT_ORDER_WRITER`: `BcfMaint` writes `IfcTask` and `IfcProjectOrder` on acceptance; `MaintenanceApp` leaves that to another app and links to the `IfcTask` it finds |
| `Maintenance__*` | `Domain/Bcf/BcfVocabulary.cs` | the IRIs of the maintenance model |

Fixed in code (derived from the client id): the inbox `ekkodale.gaeco.graph.inbox.app-bcf-maint`, the
consumer groups `app-bcf-maint.graph`, `app-bcf-maint.usecase` and `app-bcf-maint.ifc`, the
transactional id `app-bcf-maint.outbox`.

## Labels

The client roles `bcf-operator`, `bcf-provider` and `bcf-reporter` come from the labels
`app.client.role.*`; the viewer's classes from `app.mfe.viewer.classifications`.

## Package variables

The package's own variables (`_docker/.env.example`, `.env.schema.yaml`): the image tags,
`BCFMAINT_MOUNT_ROUTE` (default `/bcfmaint`), `BCFMAINT_DEFAULT_ROLE`, `BCFMAINT_ORDER_WRITER`,
`BCFMAINT_S3_PUBLIC_ADDRESS` and `BCFMAINT_POSTGRES_PASSWORD`; the rest are shared platform values.
