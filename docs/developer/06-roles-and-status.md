# Roles and status

The role comes from the client roles `bcf-operator`, `bcf-provider` and `bcf-reporter` of
`app-bcf-maint` (labels `app.client.role.*`; token with `aud` `app-bcf-maint`), checked in that order;
otherwise `Bcf__DefaultRole`. The allowed status per role is in the catalog. *Done* needs *Accepted*
before it and a proof: a document of this topic that references the topic by `document_guid`. The
BCF-XML import takes status and authors from the file and therefore needs the project action `update`
(operators).

`bcf_topic.version` is a concurrency token: a change on an outdated state answers `409`, and its graph
changes in the outbox are dropped with the transaction.
