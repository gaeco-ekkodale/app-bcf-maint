# Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
#
# This file is part of the gaeco platform system.
#
# Use of this file is governed by the terms of the license
# in LICENSE.md at the root of this repository.
# Unauthorized copying, modification, distribution, or use of this file,
# via any medium, is strictly prohibited except as expressly permitted
# under that license.

"""Demo data of bcfMaint: maintenance requests on the demo building (Medical Clinic).

Runs through start.bat demo after the core demo seed, see the developer docs
"Demo data of an app".

1. Gives the group Admin write rights in the demo use case on every class bcfMaint writes to the graph
   (bcfmaint-accessrights.json), unless it has them, and waits until the router knows them: it rejects
   a batch with values the use case may not write.
2. Imports requests.bcfzip (written by tools/make_testdata.py) into the BCF project of the building,
   unless every topic of it is there: seven requests in different states (open, accepted, in progress,
   rejected, withdrawn, closed) on a door, a window, a wall, a room and the building of
   Clinic_Architectural.ifc, and on an air handling unit without IFC. The topic GUIDs are fixed, so the
   import never duplicates one.
3. Waits until the link node of the first request is in the graph.
"""
import json
import os
import uuid
import zipfile
from pathlib import Path

os.environ.setdefault("KEYCLOAK_CLIENT_ID", "app-bcf-maint")
import gaeco_demo as g  # noqa: E402

HERE = Path(__file__).resolve().parent
BCFMAINT = os.environ.get("BCFMAINT_URL", "http://bcf-maint-server").rstrip("/")
ARCHIVE = HERE / "requests.bcfzip"
# The link node of a topic is UUIDv5 over its GUID (BcfVocabulary.NodeIdNamespace).
NODE_NAMESPACE = uuid.UUID("6b2f4e1a-9c3d-5e7f-8a1b-2c4d6e8f0a13")


def archive_topics():
    """The topic GUIDs of the archive: its folders."""
    with zipfile.ZipFile(ARCHIVE) as archive:
        return sorted({name.split("/", 1)[0] for name in archive.namelist() if name.endswith("/markup.bcf")})


def project_of(admin, use_case, building):
    """The BCF project of the building; bcfMaint creates one per building of its use cases."""
    def attempt():
        status, project = g.call("GET", f"{BCFMAINT}/api/projects/by-building/{building}?use_case={use_case}", admin.get())
        if status == 404:
            return "wait", "bcfMaint has no project for it yet"
        if status != 200:
            return "wait", f"HTTP {status} {g.short(project)}"
        return project

    return g.wait_until(f"the BCF project of {g.DEMO_BUILDING}", attempt)


def existing_topics(admin, project):
    status, topics = g.call("GET", f"{BCFMAINT}/bcf/3.0/projects/{project}/topics", admin.get())
    if status != 200:
        raise SystemExit(f"ERROR: GET the topics of the project answered HTTP {status}: {g.short(topics)}")
    return {topic["guid"] for topic in topics}


def main():
    admin = g.Admin(["core-use-case", "core-access", "core-instance", "app-bcf-maint"])
    use_case = g.use_case_id(admin)
    building = g.find_node(admin, use_case, g.DEMO_BUILDING, "Building")
    g.wait_for_http("the bcfMaint server", f"{BCFMAINT}/health")

    g.log(f"Rights of the group {g.ADMIN_GROUP} on the classes bcfMaint writes:")
    rights = json.loads((HERE / "bcfmaint-accessrights.json").read_text(encoding="utf-8"))
    g.import_rights(admin, use_case, rights)
    g.wait_for_rights(use_case, [(r["classificationId"], r["propertyId"]) for r in rights["accessRights"]], admin=admin)

    project = project_of(admin, use_case, building["id"])["project_id"]
    wanted = archive_topics()
    missing = [guid for guid in wanted if guid not in existing_topics(admin, project)]
    if not missing:
        g.log(f"  {len(wanted)} requests: there")
    else:
        status, report = g.send_files("POST", f"{BCFMAINT}/api/projects/{project}/bcfxml", [("file", ARCHIVE)], admin.get())
        if status != 200:
            raise SystemExit(f"ERROR: the BCF-XML import failed with HTTP {status}: {g.short(report)}")
        g.log(f"  imported {report['imported']} requests, skipped {report['skipped']}, rejected {report['rejected']}")
        for warning in report.get("warnings", []):
            g.log(f"  warning: {warning}")
        still_missing = [guid for guid in wanted if guid not in existing_topics(admin, project)]
        if still_missing:
            raise SystemExit(f"ERROR: the import left out {len(still_missing)} requests, e.g. {still_missing[0]}.")

    link = str(uuid.uuid5(NODE_NAMESPACE, wanted[0]))

    def in_graph():
        status, _ = g.call("GET", f"{g.INSTANCE}/{use_case}/Instances/{link}", admin.get())
        return True if status == 200 else ("wait", f"HTTP {status}")

    g.wait_until("the link node of the first request in the graph", in_graph)
    g.log(f"Demo data of bcfMaint in '{g.USE_CASE}' for {building['name']}: {len(wanted)} requests.")


if __name__ == "__main__":
    main()
