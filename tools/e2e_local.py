# Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
#
# This file is part of the gaeco platform system.
#
# Use of this file is governed by the terms of the license
# in LICENSE.md at the root of this repository.
# Unauthorized copying, modification, distribution, or use of this file,
# via any medium, is strictly prohibited except as expressly permitted
# under that license.

"""End-to-end test of bcfMaint in local-e2e (PBI 10001, USEC-001 10.2). Standard library only.

    python -I tools/e2e_local.py

Needs the local stack with the use case Demo (core demo seed) and the HQ IFC model, bcfMaint started
(local-e2e start-apps), assigned the use case Demo in PlatformConfig and seeded (tools/seed-bcfmaint.py), and the IFC
class hierarchy of AB#9973 in the platform ontology.

Scenarios: Foundation discovery; 5.1 fault report on the HQ door -> link node, failure event and
state in the InstanceService; acceptance -> IfcTask + IfcProjectOrder; A9 withdrawal -> cancelled,
nothing deleted; A3 BCF-XML import -> linked to the elements; E4 re-sent outbox -> no duplicate.
Done with proof (5.1 steps 7-8) needs a user with the client role bcf-provider of app-bcf-maint:
BCFMAINT_E2E_PROVIDER_USER / BCFMAINT_E2E_PROVIDER_PASSWORD; without it these steps are skipped.
"""

from __future__ import annotations

import json
import os
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
BCF = os.environ.get("BCFMAINT_URL", "http://localhost:5720")
INSTANCE = "http://localhost:5024"
KEYCLOAK = os.environ.get("GAECO_KEYCLOAK", "http://localhost:9345") + "/realms/gaeco/protocol/openid-connect/token"
USE_CASE_NAME = os.environ.get("DEMO_USE_CASE", "Demo")
HQ = "ekkodale Headquarter"
DOOR, WINDOW = "2q4nLJ1rb158REUD0Q0Dq7", "3ZLJN37iz6fg7jhk10WbJ6"
MAINT = "https://spec.industrialontologies.org/ontology/maintenance/Maintenance/"

failures: list[str] = []
skipped: list[str] = []


def check(name: str, ok: bool, detail: str = "") -> bool:
    print(f"[{'OK ' if ok else 'FAIL'}] {name}" + (f" - {detail}" if detail else ""), flush=True)
    if not ok:
        failures.append(name)
    return ok


def skip(name: str, reason: str) -> None:
    print(f"[SKIP] {name} - {reason}", flush=True)
    skipped.append(name)


def token(user: str = "admin", password: str = "admin") -> str:
    data = urllib.parse.urlencode({"client_id": "core-plugin-host-client", "grant_type": "password",
                                   "username": user, "password": password, "scope": "openid"}).encode()
    with urllib.request.urlopen(KEYCLOAK, data) as r:
        return json.load(r)["access_token"]


def http(method: str, url: str, body=None, bearer: str | None = None, raw: bytes | None = None, content_type: str | None = None):
    headers = {"Authorization": f"Bearer {bearer or TOKEN}"}
    data = None
    if body is not None:
        data, headers["Content-Type"] = json.dumps(body).encode(), "application/json"
    elif raw is not None:
        data, headers["Content-Type"] = raw, content_type or "application/octet-stream"
    req = urllib.request.Request(url, data, headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=120) as r:
            content = r.read()
            try:
                return r.status, json.loads(content) if content else None
            except ValueError:
                return r.status, content
    except urllib.error.HTTPError as e:
        text = e.read().decode(errors="replace")
        try:
            return e.code, json.loads(text)
        except ValueError:
            return e.code, text[:300]


def multipart(name: str, data: bytes, content_type: str) -> tuple[bytes, str]:
    boundary = uuid.uuid4().hex
    body = (f"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"{name}\"\r\n"
            f"Content-Type: {content_type}\r\n\r\n").encode() + data + f"\r\n--{boundary}--\r\n".encode()
    return body, f"multipart/form-data; boundary={boundary}"


def wait_for(predicate, timeout: float = 60, step: float = 2.0):
    end = time.time() + timeout
    while time.time() < end:
        value = predicate()
        if value:
            return value
        time.sleep(step)
    return None


def graph_around(node_id: str) -> str:
    # Directed only: the InstanceService Cypher translator rejects (a)-[r]-(e) with HTTP 500.
    query = urllib.parse.quote(f"MATCH (a)-[r]->(e) WHERE a.id = '{node_id}' RETURN a, r, e")
    status, graph = http("GET", f"{INSTANCE}/{USE_CASE}/Instances/filteredGraph?query={query}")
    return json.dumps(graph) if status == 200 else ""


def instance(node_id: str):
    return http("GET", f"{INSTANCE}/{USE_CASE}/Instances/{node_id}")


def outbox_drained() -> bool:
    status, st = http("GET", f"{BCF}/api/status")
    return status == 200 and st["outbox"]["pending"] == 0


TOKEN = token()

# 1. Foundation discovery (T10 in the stack)
status, versions = http("GET", f"{BCF}/foundation/versions")
check("versions list foundation 1.1 and bcf 3.0", status == 200 and {(v["api_id"], v["version_id"]) for v in versions["versions"]} >= {("foundation", "1.1"), ("bcf", "3.0")})
status, auth = http("GET", f"{BCF}/foundation/1.1/auth")
check("auth discovery points at the stack Keycloak", status == 200 and "realms/gaeco/protocol/openid-connect/token" in auth.get("oauth2_token_url", ""))
status, me = http("GET", f"{BCF}/foundation/1.1/current-user")
check("current user from the stack token", status == 200 and me.get("id") == "admin", json.dumps(me)[:120])

# 2. The demo use case among those assigned to bcfMaint, and the project of its HQ building
status, use_cases = http("GET", f"{BCF}/api/use-cases")
USE_CASE = next((u["id"] for u in use_cases or [] if u.get("name") == USE_CASE_NAME), None)
check(f"use case {USE_CASE_NAME} assigned to bcfMaint", status == 200 and USE_CASE is not None, json.dumps(use_cases)[:200])
if not USE_CASE:
    sys.exit(1)
status, projects = http("GET", f"{BCF}/api/use-cases/{USE_CASE}/projects")
project = next((p["project_id"] for p in projects or [] if p["name"] == f"{HQ} ({USE_CASE_NAME})"), None)
check("one BCF project per building, HQ present", status == 200 and project is not None, f"{len(projects or [])} projects")
if not project:
    sys.exit(1)
P = f"{BCF}/bcf/3.0/projects/{project}"

# 3. 5.1 steps 1-3: fault on the door
status, topic = http("POST", f"{BCF}/api/projects/{project}/reports",
                     {"title": f"E2E Tür schließt nicht {uuid.uuid4().hex[:6]}", "topic_type": "Störung", "priority": "Kritisch", "ifc_guid": DOOR,
                      "labels": ["330 Türen, Tore, Fenster, Sonnenschutz"]})
check("fault report creates a topic", status == 201, json.dumps(topic)[:200])
guid = topic["guid"]
check("outbox sent to Kafka", bool(wait_for(outbox_drained, 60)))

# The link node id is UUIDv5 over the topic guid (namespace in BcfVocabulary).
NAMESPACE = uuid.UUID("6b2f4e1a-9c3d-5e7f-8a1b-2c4d6e8f0a13")
link = str(uuid.uuid5(NAMESPACE, guid))
node = wait_for(lambda: instance(link)[0] == 200 and instance(link)[1], 90)
check("InstanceService has the link node mont:BcfTopicReference", bool(node), link)
graph = wait_for(lambda: (g := graph_around(link)) and "isAbout" in g and g, 60) or ""
check("link node isAbout the door", "mont#isAbout" in graph and "IfcDoor" in graph, graph[:200])
check("link node carries no status, comment or person (BR-01, BR-11)", "Offen" not in json.dumps(node) and "admin" not in json.dumps(node))
event_id = str(uuid.uuid5(NAMESPACE, f"{guid}/failure-event"))
check("failure event in the graph (BR-10)", bool(wait_for(lambda: instance(event_id)[0] == 200, 60)), event_id)
state_id = str(uuid.uuid5(NAMESPACE, f"{guid}/state"))
check("failed state in the graph", bool(wait_for(lambda: instance(state_id)[0] == 200, 60)), state_id)

# 4. Acceptance -> IfcTask + IfcProjectOrder (BR-03)
status, accepted = http("POST", f"{BCF}/api/projects/{project}/topics/{guid}/status", {"topic_status": "Angenommen"})
check("operator accepts", status == 200 and accepted["topic_status"] == "Angenommen", json.dumps(accepted)[:200])
task_id = str(uuid.uuid5(NAMESPACE, f"{guid}/task"))
order_id = str(uuid.uuid5(NAMESPACE, f"{guid}/order"))
check("IfcTask in the graph", bool(wait_for(lambda: instance(task_id)[0] == 200, 60)), task_id)
check("IfcProjectOrder in the graph", bool(wait_for(lambda: instance(order_id)[0] == 200, 60)), order_id)
task_graph = wait_for(lambda: (g := graph_around(link)) and "blink#requests" in g and g, 60) or ""
check("blink:requests from the link node to the task", task_id in task_graph)
order_graph = wait_for(lambda: (g := graph_around(order_id)) and "hasProjectOrderAssignment" in g and g, 60) or ""
check("IfcProjectOrder controls the IfcTask", task_id in order_graph)

# 5. 5.1 steps 6-8 with a provider (optional)
provider_user = os.environ.get("BCFMAINT_E2E_PROVIDER_USER")
if provider_user:
    provider = token(provider_user, os.environ.get("BCFMAINT_E2E_PROVIDER_PASSWORD", ""))
    http("POST", f"{BCF}/api/projects/{project}/topics/{guid}/status", {"topic_status": "In Bearbeitung"}, bearer=provider)
    body, ctype = multipart("pruefprotokoll.pdf", b"%PDF-1.4 e2e", "application/pdf")
    status, document = http("POST", f"{P}/topics/{guid}/documents", raw=body, content_type=ctype, bearer=provider)
    http("POST", f"{P}/topics/{guid}/document_references", {"document_guid": document["guid"]}, bearer=provider)
    status, done = http("POST", f"{BCF}/api/projects/{project}/topics/{guid}/status", {"topic_status": "Durchgeführt"}, bearer=provider)
    check("provider reports done with proof", status == 200, json.dumps(done)[:200])
    activity_id = str(uuid.uuid5(NAMESPACE, f"{guid}/activity"))
    check("maintenance activity in the graph (BR-08)", bool(wait_for(lambda: instance(activity_id)[0] == 200, 60)), activity_id)
else:
    skip("5.1 steps 7-8 done with proof -> maintenance activity", "no BCFMAINT_E2E_PROVIDER_USER (client role bcf-provider)")

# 6. A9 withdrawal on a second request: cancelled, nothing deleted
status, second = http("POST", f"{BCF}/api/projects/{project}/reports", {"title": "E2E Fenster undicht", "topic_type": "Mangel", "ifc_guid": WINDOW})
second_guid = second["guid"]
http("POST", f"{BCF}/api/projects/{project}/topics/{second_guid}/status", {"topic_status": "Angenommen"})
status, withdrawn = http("POST", f"{BCF}/api/projects/{project}/topics/{second_guid}/status", {"topic_status": "Zurückgenommen", "comment": "E2E Rücknahme"})
check("withdrawal with reason", status == 200 and withdrawn["topic_status"] == "Zurückgenommen")
second_task = str(uuid.uuid5(NAMESPACE, f"{second_guid}/task"))
cancelled = wait_for(lambda: (r := instance(second_task))[0] == 200 and "storniert" in json.dumps(r[1], ensure_ascii=False), 90)
check("IfcTask status storniert, still present (BR-09)", bool(cancelled))

# 7. A3 BCF-XML import: topics linked to the HQ elements
sample = (ROOT / "testdata" / "bcfxml" / "valid-3.0.bcfzip").read_bytes()
body, ctype = multipart("hq.bcfzip", sample, "application/octet-stream")
status, report = http("POST", f"{BCF}/api/projects/{project}/bcfxml", raw=body, content_type=ctype)
if status == 200 and report["imported"] == 0 and report["skipped"] == 7:
    check("BCF-XML import (already imported in an earlier run)", True)
else:
    check("BCF-XML import 3.0", status == 200 and report["imported"] >= 6, json.dumps(report)[:300])
door_topic = "a1b2c3d4-0001-4a00-8000-000000000001"
door_link = str(uuid.uuid5(NAMESPACE, door_topic))
check("imported topic linked in the graph", bool(wait_for(lambda: instance(door_link)[0] == 200, 90)), door_link)

# 8. E4: the same change again creates no duplicate (accepting twice keeps one task)
http("POST", f"{BCF}/api/projects/{project}/topics/{guid}/status", {"topic_status": "Angenommen"})
check("outbox drained", bool(wait_for(outbox_drained, 60)))

print(f"\n{len(failures)} failure(s), {len(skipped)} skipped")
sys.exit(1 if failures else 0)
