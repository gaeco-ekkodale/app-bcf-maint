# Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
#
# This file is part of the gaeco platform system.
#
# Use of this file is governed by the terms of the license
# in LICENSE.md at the root of this repository.
# Unauthorized copying, modification, distribution, or use of this file,
# via any medium, is strictly prohibited except as expressly permitted
# under that license.

"""Generates the bcfMaint ontologies (PBI 9981, 9982). Standard library only.

    python -I tools/generate_ontology.py                                  # compact (needs AB#9973)
    python -I tools/generate_ontology.py --explicit <ifc4_3.guideline>    # every IFC subclass listed

Output:

    _docker/gaeco/mont-bcf.ttl           mont:BcfTopicReference, mont:BcfDocument, mont:isAbout (USEC-001 9.4.1)
    _docker/gaeco/blink-maintenance.ttl  IOF Maintenance 202601 classes, BLINK relations, IFC typing (USEC-001 2.6)

The files belong to the package: the PlatformConfig Server uploads them from its gaeco/ folder.

Ranges are plain IRIs, not owl:unionOf (USEC-001 9.4.1 asks for unionOf): the InstanceService reads
domains and ranges with ``FILTER(isIRI(?range))`` (OntologyParserService), a unionOf is a blank node
and would be dropped. The union stays as documentation in an
owl:equivalentClass of mont:BcfTopicTarget, which the parser ignores.

Compact (default): the ranges name the base classes of 9.4.1 (IfcElement, IfcSpace, IfcSystem,
IfcBuilding); the InstanceService widens along rdfs:subClassOf, which the IFC relation TTL carries up
to IfcRoot since IfcTTL/gaeco-ext AB#9973. --explicit lists every subclass from the class tree of the
IFC guideline instead (the mont-aas.ttl / mont-bactwin.ttl pattern), for stacks without AB#9973.
"""

from __future__ import annotations

import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
IFC = "https://identifier.buildingsmart.org/uri/buildingsmart/ifc/4.3/class/"
S223 = "http://data.ashrae.org/standard223#"
IBPDI_BUILDING = "https://ibpdi.org/ontology/2.0/Building"

# USEC-001 9.4.1: element, space, system, building (IFC and platform building), 223P equipment.
IFC_ROOTS = ["IfcElement", "IfcSpace", "IfcSystem", "IfcBuilding"]
S223_EQUIPMENT = [
    "Equipment", "AirHandlingUnit", "Fan", "Pump", "Damper", "Coil", "HeatingCoil", "CoolingCoil", "Filter",
    "Humidifier", "VariableFrequencyDrive", "ElectricityBreaker", "Actuator", "Sensor", "TemperatureSensor",
    "PressureSensor", "HumiditySensor", "ParticulateSensor",
]

PREFIXES = """\
@prefix rdf:  <http://www.w3.org/1999/02/22-rdf-syntax-ns#> .
@prefix rdfs: <http://www.w3.org/2000/01/rdf-schema#> .
@prefix owl:  <http://www.w3.org/2002/07/owl#> .
@prefix dcterms: <http://purl.org/dc/terms/> .
@prefix mont: <https://gaeco.ekkodale.com/ontology/mont#> .
@prefix ifc:  <https://identifier.buildingsmart.org/uri/buildingsmart/ifc/4.3/class/> .
@prefix s223: <http://data.ashrae.org/standard223#> .
@prefix ibpdi: <https://ibpdi.org/ontology/2.0/> .
@prefix maint: <https://spec.industrialontologies.org/ontology/maintenance/Maintenance/> .
@prefix core: <https://spec.industrialontologies.org/ontology/core/Core/> .
@prefix bfo:  <http://purl.obolibrary.org/obo/> .
@prefix blink: <https://gaeco.ekkodale.com/ontology/blink#> .
@prefix gaeco: <https://gaeco.ekkodale.com/ontology/> .
"""


def load_tree(path: str) -> dict[str, str | None]:
    """Classification identifier -> parent identifier, from the Parent chain of the guideline."""
    with open(path, encoding="utf-8-sig") as f:
        guideline = json.load(f)
    ids = {}
    stack = [guideline]
    while stack:
        o = stack.pop()
        if isinstance(o, dict):
            if "$id" in o:
                ids[o["$id"]] = o
            stack.extend(o.values())
        elif isinstance(o, list):
            stack.extend(o)

    def res(o):
        return ids[o["$ref"]] if isinstance(o, dict) and "$ref" in o else o

    parent: dict[str, str | None] = {}
    for c in (res(c) for c in guideline["Domain"]["Classifications"]["$values"]):
        rel = res(c.get("Parent")) if c.get("Parent") else None
        item = res(rel.get("Item")) if rel and rel.get("Item") else None
        parent[c["Identifier"]] = item["Identifier"] if item else None
    return parent


def descendants(parent: dict[str, str | None], root: str) -> list[str]:
    out = []
    for cls in parent:
        p = parent[cls]
        seen = set()
        while p and p not in seen:
            seen.add(p)
            if p == root:
                out.append(cls)
                break
            p = parent.get(p)
    return out


def curie(iri: str) -> str:
    for prefix, ns in (("ifc:", IFC), ("s223:", S223), ("ibpdi:", "https://ibpdi.org/ontology/2.0/")):
        if iri.startswith(ns) and all(ch.isalnum() or ch == "_" for ch in iri[len(ns):]):
            return prefix + iri[len(ns):]
    return f"<{iri}>"


def iri_list(iris: list[str], indent: str = "        ") -> str:
    return (",\n" + indent).join(curie(i) for i in iris)


def esc(text: str) -> str:
    return text.replace("\\", "\\\\").replace('"', '\\"')


def targets(parent: dict[str, str | None] | None) -> tuple[list[str], list[str]]:
    """(all target classes, IfcElement and subclasses); without a class tree only the base classes."""
    if parent is None:
        base = [IFC + r for r in IFC_ROOTS] + [IBPDI_BUILDING] + [S223 + c for c in S223_EQUIPMENT]
        return sorted(base), [IFC + "IfcElement"]
    classes: set[str] = set()
    elements: set[str] = set()
    for local in IFC_ROOTS:
        root = IFC + local
        if root not in parent:
            raise SystemExit(f"{root} is not in the guideline")
        found = {root, *descendants(parent, root)}
        classes |= found
        if local == "IfcElement":
            elements = found
    classes.add(IBPDI_BUILDING)
    classes.update(S223 + c for c in S223_EQUIPMENT)
    return sorted(classes), sorted(elements)


def mont_bcf(catalog: dict, all_targets: list[str]) -> str:
    lines = [PREFIXES, """
<https://gaeco.ekkodale.com/ontology/mont-bcf>
    a owl:Ontology ;
    rdfs:label "mont BCF extension (bcfMaint)" ;
    rdfs:comment "Links BCF topics (maintenance requests) of the bcfMaint BCF server to the building objects they are about, via CIDOC CRM P129 is about. Content, status, comments and persons stay in the BCF server (USEC-001 BR-01, BR-11)." ;
    dcterms:source <https://github.com/buildingSMART/BCF-API/tree/release_3_0> ;
    dcterms:publisher "ekkodale GmbH" .
"""]
    c = catalog["classification"]
    lines.append(f"""mont:BcfTopicReference a rdfs:Class, owl:Class ;
    rdfs:subClassOf mont:DigitalResource ;
    rdfs:label "{esc(c['name'])}" ;
    rdfs:comment "{esc(c['definition'])}" .

mont:BcfDocument a rdfs:Class, owl:Class ;
    rdfs:subClassOf mont:DigitalResource ;
    rdfs:label "BCF Document" ;
    rdfs:comment "A document of the bcfMaint Document Service, e.g. the proof of a done maintenance (USEC-001 9.5). The file lies in gaeco-s3; linked to the maintenance activity via mont:isAbout." .

mont:BcfTopicTarget a owl:Class ;
    rdfs:label "BCF topic target" ;
    rdfs:comment "Documentation of USEC-001 9.4.1: what a BCF topic may be about. The platform reads the explicit rdfs:range of mont:isAbout below, not this union." ;
    owl:equivalentClass [ a owl:Class ; owl:unionOf ( ifc:IfcElement ifc:IfcSpace ifc:IfcSystem ifc:IfcBuilding ibpdi:Building s223:Equipment ) ] .

### Datatype properties (values on the node, keys = guideline property identifiers)
""")
    for p in catalog["properties"]:
        lines.append(f"""<{p['iri']}> a owl:DatatypeProperty ;
    rdfs:label "{esc(p['name'])}" ;
    rdfs:comment "{esc(p['description'])}" ;
    rdfs:domain mont:BcfTopicReference .
""")
    for local, label, comment in [
        ("Name", "Name", "Display name: the file name (InstanceNaming)."),
        ("bucket", "Bucket", "gaeco-s3 bucket of the file."),
        ("objectKey", "Object Key", "Object key of the file in the bucket."),
        ("mediaType", "Media Type", "Media type of the file."),
        ("documentGuid", "Document GUID", "guid of the document in the BCF Document Service (document_guid of the document reference)."),
    ]:
        lines.append(f"""<https://gaeco.ekkodale.com/ontology/mont/BcfDocument/{local}> a owl:DatatypeProperty ;
    rdfs:label "{label}" ;
    rdfs:comment "{comment}" ;
    rdfs:domain mont:BcfDocument .
""")
    lines.append(f"""### Object property
# mont:isAbout is declared in mont.ttl; re-declared with the bcfMaint domains and ranges. Every target
# class is listed (see the generator for why not owl:unionOf).
mont:isAbout a owl:ObjectProperty ;
    rdfs:label "is about" ;
    rdfs:comment "Links a BCF topic reference to the element, space, system, building or 223P equipment it is about (USEC-001 9.4.1), and a BCF document to the maintenance activity it proves. To be treated as 'P129_is_about' of CIDOC CRM." ;
    rdfs:domain mont:BcfTopicReference, mont:BcfDocument ;
    rdfs:range maint:MaintenanceActivity,
        {iri_list(all_targets)} .
""")
    return "\n".join(lines)


def blink_maintenance(all_targets: list[str], elements: list[str]) -> str:
    task = curie(IFC + "IfcTaskMAINTENANCE")
    order = curie(IFC + "IfcProjectOrderMAINTENANCEWORKORDER")
    return PREFIXES + f"""
<https://gaeco.ekkodale.com/ontology/blink-maintenance>
    a owl:Ontology ;
    rdfs:label "BLINK maintenance (bcfMaint)" ;
    rdfs:comment "The part of the BLINK maintenance model bcfMaint writes: IOF Maintenance 202601 for the executed maintenance, failure events and states; BLINK glue relations between BCF request, IfcTask order and IOF activity; IFC typing of order and element. Domains and ranges list classes explicitly for the relation check of the InstanceService." ;
    dcterms:source <https://spec.industrialontologies.org/portal/release/202601/maintenance.html> ;
    dcterms:publisher "ekkodale GmbH" .

### IOF Maintenance 202601 / IOF Core (MIT) - the classes bcfMaint uses

maint:MaintenanceActivity a owl:Class ; rdfs:label "Maintenance Activity" ;
    rdfs:comment "A maintenance process that happened (BFO process). Written when a request is reported done; actual time = report time (USEC-001 9.5)." .
maint:FailureEvent a owl:Class ; rdfs:label "Failure Event" ;
    rdfs:comment "The event of a failure, written automatically for a fault request (BR-10)." .
maint:MaintenanceState a owl:Class ; rdfs:label "Maintenance State" .
maint:FailedState a owl:Class ; rdfs:subClassOf maint:MaintenanceState ; rdfs:label "Failed State" .
maint:DegradedState a owl:Class ; rdfs:subClassOf maint:MaintenanceState ; rdfs:label "Degraded State" .
maint:OperatingState a owl:Class ; rdfs:subClassOf maint:MaintenanceState ; rdfs:label "Operating State" .
maint:MaintenanceWorkOrderRecord a owl:Class ; rdfs:label "Maintenance Work Order Record" .
core:MaintainableMaterialItem a owl:Class ; rdfs:label "Maintainable Material Item" .

### IFC typing (BLINK proposals, USEC-001 2.6): class-level, so a node keeps one classification.
{order} rdfs:subClassOf maint:MaintenanceWorkOrderRecord .
{task} rdfs:subClassOf ifc:IfcTask .
{chr(10).join(f"{curie(e)} rdfs:subClassOf core:MaintainableMaterialItem ." for e in elements)}

### Datatype properties of the IOF nodes (guideline blink-maintenance)
<https://gaeco.ekkodale.com/ontology/blink/FailureEvent/Name> a owl:DatatypeProperty ; rdfs:label "Name" ; rdfs:domain maint:FailureEvent .
<https://gaeco.ekkodale.com/ontology/blink/FailureEvent/occurredAt> a owl:DatatypeProperty ; rdfs:label "occurred at" ;
    rdfs:comment "Time of the fault report (ISO 8601 UTC)." ; rdfs:domain maint:FailureEvent .
<https://gaeco.ekkodale.com/ontology/blink/MaintenanceState/Name> a owl:DatatypeProperty ; rdfs:label "Name" ;
    rdfs:domain maint:FailedState, maint:DegradedState, maint:OperatingState .
<https://gaeco.ekkodale.com/ontology/blink/MaintenanceActivity/Name> a owl:DatatypeProperty ; rdfs:label "Name" ; rdfs:domain maint:MaintenanceActivity .
<https://gaeco.ekkodale.com/ontology/blink/MaintenanceActivity/occurredAt> a owl:DatatypeProperty ; rdfs:label "occurred at" ;
    rdfs:comment "Actual time of the maintenance = time of the done report (USEC-001 9.5, NOTE-014 O3)." ; rdfs:domain maint:MaintenanceActivity .

### Object properties

maint:hasMaintenanceState a owl:ObjectProperty ;
    rdfs:label "has maintenance state" ;
    rdfs:domain {iri_list(all_targets)} ;
    rdfs:range maint:FailedState, maint:DegradedState, maint:OperatingState .

maint:initiates a owl:ObjectProperty ;
    rdfs:label "initiates" ;
    rdfs:comment "A failure event initiates the failed/degraded state; a maintenance activity the operating state (NOTE-014 O5)." ;
    rdfs:domain maint:FailureEvent, maint:MaintenanceActivity ;
    rdfs:range maint:FailedState, maint:DegradedState, maint:OperatingState .

bfo:BFO_0000057 a owl:ObjectProperty ;
    rdfs:label "has participant" ;
    rdfs:comment "BFO: the failure event / maintenance activity has the maintained object as participant." ;
    rdfs:domain maint:FailureEvent, maint:MaintenanceActivity ;
    rdfs:range {iri_list(all_targets)} .

blink:requests a owl:ObjectProperty ;
    rdfs:label "requests" ;
    rdfs:comment "BLINK: the BCF request (link node) requests the maintenance order (IfcTask) created on acceptance (USEC-001 BR-03)." ;
    rdfs:domain mont:BcfTopicReference ;
    rdfs:range {task} .

blink:realizedBy a owl:ObjectProperty ;
    rdfs:label "realized by" ;
    rdfs:comment "BLINK: the planned task is realized by the executed maintenance activity (NOTE-014 O6, USEC-001 BR-08)." ;
    rdfs:domain {task} ;
    rdfs:range maint:MaintenanceActivity .

gaeco:hasAssignedElement a owl:ObjectProperty ;
    rdfs:label "has assigned element" ;
    rdfs:comment "IfcRelAssignsToProduct (IfcTTL scheduling domain), re-declared for the maintenance task and every bcfMaint target." ;
    rdfs:domain {task} ;
    rdfs:range {iri_list(all_targets)} .

gaeco:hasProjectOrderAssignment a owl:ObjectProperty ;
    rdfs:label "has project order assignment" ;
    rdfs:comment "IfcRelAssignsToControl: the IfcProjectOrder (maintenance work order) controls the IfcTask. To move into the IfcTTL scheduling templates." ;
    rdfs:domain {order} ;
    rdfs:range {task} .
"""


def main() -> None:
    explicit = len(sys.argv) > 2 and sys.argv[1] == "--explicit"
    if len(sys.argv) > 1 and not explicit:
        raise SystemExit(__doc__)
    catalog = json.loads((ROOT / "ontology" / "mont-bcf-catalog.json").read_text(encoding="utf-8"))
    parent = load_tree(sys.argv[2]) if explicit else None
    all_targets, elements = targets(parent)
    models = ROOT / "_docker" / "gaeco"
    (models / "mont-bcf.ttl").write_text(mont_bcf(catalog, all_targets), encoding="utf-8", newline="\n")
    (models / "blink-maintenance.ttl").write_text(blink_maintenance(all_targets, elements), encoding="utf-8", newline="\n")
    print(f"mode {'explicit' if explicit else 'compact (AB#9973)'}: mont:isAbout range {len(all_targets)} classes, "
          f"{len(elements)} element typing(s)")


if __name__ == "__main__":
    main()
