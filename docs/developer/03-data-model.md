# Data model

## Graph model

What bcfMaint writes into the graph (BLINK with IOF Maintenance) is listed in the
[README](../../README.md); the model, its design, the catalog and the generators are in
[../../ontology/README.md](../../ontology/README.md).

## Storage

PostgreSQL: the BCF data (`bcf_project`, `bcf_topic`, `bcf_comment`, `bcf_viewpoint`, `bcf_bitmap`,
`bcf_document`, `bcf_document_reference`), the events (`bcf_event`), `outbox_message`, the IFC files
(`ifc_file`), the read positions (`consumer_checkpoint`) and the two projections (`graph_*`,
`usecase_*`). Migrations run at startup. Binary content is in `gaeco-s3`, bucket `bcfmaint`.
