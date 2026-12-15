# Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
#
# This file is part of the gaeco platform system.
#
# Use of this file is governed by the terms of the license
# in LICENSE.md at the root of this repository.
# Unauthorized copying, modification, distribution, or use of this file,
# via any medium, is strictly prohibited except as expressly permitted
# under that license.

"""Prepares a running local gaeco stack for testing bcfMaint (local-e2e, PBI 9982).

    python -I tools/seed-bcfmaint.py [rights] [verify]      (default: both)

The models (mont-bcf, blink-maintenance) come with the package (_docker/gaeco/), mont with the
platform; the PlatformConfig Server uploads them when the package is installed, not this script.

  rights   Admin group: a Write class rule on every class bcfMaint writes (link node, proof,
           IOF failure event/states/activity, IfcTask/IfcProjectOrder maintenance) in use case Demo,
           one per guideline that holds the class (PATCH api/AccessRules/usecase/{id}/usergroup/{id} of the
           v3 AccessService; a class rule covers the properties, the AccessService expands and publishes
           it, there is no commit call any more). A use case "contains" a classification exactly through
           such rights. Classes that already have the rule are left alone. Waits until the guidelines have
           reached the AccessService. Needs the app package installed (models uploaded).
  verify   lists what reached the AccessService (guidelines, properties of each class) and the
           InstanceService (classification of the use case, relations from the ontologies). The
           OntologyService and GuidelineService take only tokens of their own clients (core-ontology,
           core-guideline), which the PluginHost exchanges for no user, so the step does not ask them.

The rights step goes the way the browser goes: the admin's token of the PluginHost's login client is
exchanged by the PluginHost (POST api/plugins/{client}/token) for one of the called service's client
(core-access, core-instance); the AccessService changes rules only for its client role admin, which the
group Admin holds.

Idempotent; stdlib only. Settings via environment: GAECO_KEYCLOAK, GAECO_PLUGINHOST, GAECO_ACCESS,
GAECO_INSTANCE, GAECO_USE_CASE (name, default Demo), GAECO_ADMIN_GROUP.
"""

import json
import os
import sys
import time
import urllib.parse
import urllib.request
from urllib.error import HTTPError

HERE = os.path.dirname(os.path.abspath(__file__))
KEYCLOAK = os.environ.get("GAECO_KEYCLOAK", "http://localhost:9345")
PLUGINHOST = os.environ.get("GAECO_PLUGINHOST", "http://localhost:5240")
ACCESS = os.environ.get("GAECO_ACCESS", "http://localhost:5131")
ACCESS_CLIENT = "core-access"
INSTANCE = os.environ.get("GAECO_INSTANCE", "http://localhost:5024")
INSTANCE_CLIENT = "core-instance"
USE_CASE_NAME = os.environ.get("GAECO_USE_CASE", "Demo")
ADMIN_GROUP = os.environ.get("GAECO_ADMIN_GROUP", "afc11091-e386-4490-9ea9-00eb02fe6b7f")  # /Admin in the shipped realm
WRITE = "Write"

MONT = "https://gaeco.ekkodale.com/ontology/mont#"
IFC = "https://identifier.buildingsmart.org/uri/buildingsmart/ifc/4.3/class/"
IOF = "https://spec.industrialontologies.org/ontology/maintenance/Maintenance/"
CLASSES = [MONT + "BcfTopicReference", MONT + "BcfDocument",
           IOF + "FailureEvent", IOF + "FailedState", IOF + "DegradedState", IOF + "OperatingState", IOF + "MaintenanceActivity",
           IFC + "IfcTaskMAINTENANCE", IFC + "IfcProjectOrderMAINTENANCEWORKORDER"]

_token = {"value": None, "at": 0.0}
_exchanged = {}


def token():
    if _token["value"] and time.time() - _token["at"] < 120:
        return _token["value"]
    form = urllib.parse.urlencode({
        "grant_type": "password", "client_id": "core-plugin-host-client",
        "username": "admin", "password": "admin"}).encode()
    with urllib.request.urlopen(f"{KEYCLOAK}/realms/gaeco/protocol/openid-connect/token", form) as r:
        _token.update(value=json.load(r)["access_token"], at=time.time())
    return _token["value"]


def exchanged_token(client):
    """A token of the service's client, exchanged by the PluginHost for the admin's; kept for two minutes."""
    value, at = _exchanged.get(client, (None, 0.0))
    if value and time.time() - at < 120:
        return value
    # No body, so no content type: the token to exchange is the one in the header.
    req = urllib.request.Request(f"{PLUGINHOST}/api/plugins/{client}/token", method="POST",
                                 headers={"Authorization": f"Bearer {token()}"})
    try:
        with urllib.request.urlopen(req, timeout=30) as r:
            value = json.load(r)["access_token"]
    except HTTPError as e:
        raise SystemExit(f"token of {client}: HTTP {e.code} {e.read().decode('utf-8', 'replace')[:300]} "
                         "- is the app installed and admin in the group Admin?")
    _exchanged[client] = (value, time.time())
    return value


def call(url, method="GET", body=None, content_type="application/json", timeout=120, raw=False, client=None):
    data = json.dumps(body).encode() if body is not None and content_type == "application/json" else body
    headers = {"Authorization": f"Bearer {exchanged_token(client) if client else token()}"}
    # Only with a body: the FastEndpoints services answer a GET that names a JSON body with 400.
    if data is not None:
        headers["Content-Type"] = content_type
    req = urllib.request.Request(url, data=data, method=method, headers=headers)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as r:
            content = r.read()
            if raw:
                return content
            text = content.decode("utf-8-sig")
            return json.loads(text) if text.strip()[:1] in "[{" else text
    except HTTPError as e:
        raise SystemExit(f"{method} {url}: HTTP {e.code} {e.read().decode('utf-8', 'replace')[:500]}")


def use_case_id():
    for u in call(f"{ACCESS}/api/UseCases", client=ACCESS_CLIENT):
        if u["name"] == USE_CASE_NAME:
            return u["id"]
    raise SystemExit(f"use case {USE_CASE_NAME} not found in the AccessService - is the stack seeded?")


def holders():
    """{class: [ids of the guidelines that hold it]} as the AccessService knows them."""
    wanted = set(CLASSES)
    held = {}
    for _ in range(60):  # the guidelines reach the AccessService through Kafka
        held = {}
        for g in call(f"{ACCESS}/api/Guidelines", client=ACCESS_CLIENT):
            for c in call(f"{ACCESS}/api/Guidelines/{g['id']}/classes", client=ACCESS_CLIENT):
                if c["id"] in wanted:
                    held.setdefault(c["id"], set()).add(g["id"])
        if len(held) == len(wanted):
            return held
        time.sleep(5)
    missing = [c.rsplit("#", 1)[-1].rsplit("/", 1)[-1] for c in sorted(wanted - set(held))]
    raise SystemExit(f"no guideline of the AccessService holds {missing} - package not installed "
                     "(start.bat models) or not propagated yet?")


def rights(uc):
    held = holders()
    rules = call(f"{ACCESS}/api/AccessRules/usecase/{uc}", client=ACCESS_CLIENT)["rules"]
    have = {(r["guidelineId"].lower(), r["classificationId"]) for r in rules
            if not r.get("propertyId") and r["userGroupId"].lower() == ADMIN_GROUP.lower()
            and r["right"] in (WRITE, 1)}
    changes = [{"guidelineId": g, "classificationId": cls, "right": WRITE}
               for cls in CLASSES for g in sorted(held[cls]) if (g.lower(), cls) not in have]
    if not changes:
        print(f"{USE_CASE_NAME}: Admin already writes all {len(CLASSES)} classes")
        return
    result = call(f"{ACCESS}/api/AccessRules/usecase/{uc}/usergroup/{ADMIN_GROUP}", "PATCH",
                  {"changes": changes}, timeout=300, client=ACCESS_CLIENT)
    print(f"{USE_CASE_NAME}: Write rules for Admin on {len(CLASSES)} classes ({len(changes)} class rules set, "
          f"{result.get('added', 0)} added, {result.get('changed', 0)} changed); "
          "the AccessService expands and publishes them")


def verify(uc):
    print("AccessService guidelines:", [(g.get("name"), g.get("id")) for g in call(f"{ACCESS}/api/Guidelines", client=ACCESS_CLIENT)
                                        if any(k in g.get("name", "").lower() for k in ("mont", "blink", "maint", "ifc"))])
    for cls in CLASSES:
        quoted = urllib.parse.quote(cls, safe="")
        props = call(f"{ACCESS}/api/Classifications/classification/{quoted}/properties", client=ACCESS_CLIENT)
        print(f"AccessService {cls}: {[p.get('id') for p in props]}")
        for _ in range(30):  # InstanceService caches the reduced guideline for 30 s
            c = call(f"{INSTANCE}/api/Classifications/usecase/{uc}/classification/{quoted}", client=INSTANCE_CLIENT)
            if isinstance(c, dict) and c:
                break
            time.sleep(5)
        print(f"InstanceService {uc} {cls}: {json.dumps(c)[:600]}")
        rel = call(f"{INSTANCE}/Ontology/{quoted}", client=INSTANCE_CLIENT)
        print(f"InstanceService relations of {cls.rsplit('#', 1)[-1].rsplit('/', 1)[-1]}: "
              + ", ".join(sorted({r.get("predicateId", "?").rsplit("#", 1)[-1].rsplit("/", 1)[-1] for r in rel if r.get("subjectId") == cls})))


if __name__ == "__main__":
    steps = sys.argv[1:] or ["rights", "verify"]
    uc = use_case_id()
    if "rights" in steps:
        rights(uc)
    if "verify" in steps:
        verify(uc)
