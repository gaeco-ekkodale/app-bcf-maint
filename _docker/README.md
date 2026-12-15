# bcfMaint

A BCF server for maintenance requests (BCF API 3.0, OpenCDE Foundation 1.1). A BCF topic is a request
for maintenance and the channel for reporting back.

- **App** "bcfMaint" in the menu: the requests of a building, the next step of the user's role
  (operator accepts, service provider reports done with a proof), new reports, BCF-XML export and
  import, the value lists.
- **Viewer** "Tickets" in the viewer bar: the state and the open requests of the selected element,
  space, system or building, and **Störung melden** (report a fault).
- **Graph**: every topic is linked to its element (`mont:BcfTopicReference` —`mont:isAbout`→ element);
  a fault writes a failure event and a state, acceptance an `IfcTask` and `IfcProjectOrder`, done the
  maintenance activity with its proof (BLINK, IOF Maintenance).
- **Models** under `gaeco/`: `mont-bcf` and `blink-maintenance`, each `.ttl` and `.guideline`,
  installed with the package.
- External BCF clients connect to `https://bcfmaint.api.<DOMAIN>` (`/foundation/versions`).

| Service | Purpose |
|---|---|
| `bcf-maint-server` | BCF API, Foundation API and app API; reads the graph of its use cases, writes its inbox; client `app-bcf-maint` |
| `bcf-maint-client` | the App (module `BcfMaintApp`, route `BCFMAINT_MOUNT_ROUTE`, default `/bcfmaint`) |
| `bcf-maint-viewer` | the Viewer (module `BcfMaintViewer`), same image |
| `bcf-maint-postgres` | the app's database |

Files (snapshots, documents) go to the platform's S3 storage, bucket `bcfmaint`. The shared variables
(`DOMAIN`, Keycloak, Kafka, S3) come from the environment; the client secret and the database password
are generated.

After the install:

1. Assign use cases to bcfMaint (Platform Config): one BCF project per building and use case.
2. Give the use cases Write on the classes bcfMaint writes (Access rights).
3. Roles are the client roles `bcf-operator`, `bcf-provider` and `bcf-reporter` of `app-bcf-maint`;
   the group `Admin` has all three. Without one a user gets `BCFMAINT_DEFAULT_ROLE`.
4. For external BCF clients, create the public Keycloak client `app-bcf-maint-bcf-client`
   (authorization code) with their redirect URIs, an audience mapper for `app-bcf-maint` and the client
   roles above in its scope. The labels do not create it.

Documentation: https://github.com/gaeco-ekkodale/app-bcf-maint/tree/main/docs
