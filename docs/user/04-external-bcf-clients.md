# External BCF clients

Any BCF API 3.0 client can work with the same requests: its server address is
`https://bcfmaint.api.<DOMAIN>`, it finds the APIs at `/foundation/versions` and signs in through
Keycloak with the client `app-bcf-maint-bcf-client`, which an admin sets up for it. A BCF project is a
building in a use case, named `Building (Use case)`.
