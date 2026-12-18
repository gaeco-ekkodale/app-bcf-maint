# Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
#
# This file is part of the gaeco platform system.
#
# Use of this file is governed by the terms of the license
# in LICENSE.md at the root of this repository.
# Unauthorized copying, modification, distribution, or use of this file,
# via any medium, is strictly prohibited except as expressly permitted
# under that license.

"""Writes the bcfMaint test data. Standard library only, deterministic output.

    python -I tools/make_testdata.py

The samples reference elements of the demo building "Medical Clinic" (Clinic_Architectural.ifc of
the gaeco demo data) by fixed IFC GlobalIds; the tests need no IFC model.

Output (testdata/):
    bcfxml/valid-3.0.bcfzip     one topic per type and per importable status (BCF-XML 3.0)
    bcfxml/valid-2.1.bcfzip     the same topics as BCF-XML 2.1
    bcfxml/invalid-*.bcfzip     one rejection rule each
    bcf-samples.json            the same cases for the API (valid topics, invalid requests, workflows)

and _docker/demo/requests.bcfzip, the valid topics for the demo seed (BCF-XML 3.0).
"""

from __future__ import annotations

import io
import json
import struct
import zipfile
import zlib
from pathlib import Path
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "testdata"
DATE = "2026-11-08T10:00:00Z"

# IFC GlobalIds of the elements of the Medical Clinic the samples refer to
CLINIC = {
    "project": "3eM8WbY_59RR5TDWry5aRV",
    "building": "3eM8WbY_59RR5TDWry5aRU",
    "storey_0": "3eM8WbY_59RR5TDWs3wwJP",
    "space_waiting": "0ztdC3L1HAzhbhMHypqbH5",
    "space_server": "0ClPCUC7jCQRnj1dhupHZb",
    "door": "1byTDaqS91rBnWJlv$nnIo",
    "door_2": "1byTDaqS91rBnWJlv$nn72",
    "window": "0otfaO0qPDAhynjJ6DmgWH",
    "wall": "35QeWibpT4DfyH3NIf2o$C",
}

# A 223P equipment node without IFC (Schema2Graph): the gaeco node id as authoring_tool_id. The
# id is the UUIDv5 of the test equipment "AHU-01".
EQUIPMENT_NODE_ID = "5e0c7a52-8f1d-5b9e-a3c4-1d2e3f405162"

FILE_NAME = "Clinic_Architectural.ifc"

# Valid topics: every topic type and every status a file may carry (done needs a proof document,
# which BCF-XML cannot carry -> invalid sample).
VALID = [
    {"guid": "a1b2c3d4-0001-4a00-8000-000000000001", "type": "Störung", "status": "Offen", "priority": "Kritisch",
     "labels": ["330 Türen, Tore, Fenster, Sonnenschutz"], "stage": "Betrieb", "title": "Tür schließt nicht",
     "ifc_guid": CLINIC["door"], "comment": "Türschließer defekt, Tür bleibt offen."},
    {"guid": "a1b2c3d4-0002-4a00-8000-000000000002", "type": "Mangel", "status": "Angenommen", "priority": "Normal",
     "labels": ["330 Türen, Tore, Fenster, Sonnenschutz"], "stage": "Abnahme", "title": "Fensterdichtung undicht",
     "ifc_guid": CLINIC["window"], "comment": "Bei Schlagregen Wassereintritt."},
    {"guid": "a1b2c3d4-0003-4a00-8000-000000000003", "type": "Gewährleistung", "status": "In Bearbeitung", "priority": "Hoch",
     "labels": ["430 Lufttechnische Anlagen"], "stage": "Gewährleistung", "title": "Raumklima Wartebereich zu warm",
     "ifc_guid": CLINIC["space_waiting"], "comment": None},
    {"guid": "a1b2c3d4-0004-4a00-8000-000000000004", "type": "Information", "status": "Abgelehnt", "priority": "Niedrig",
     "labels": ["300 Bauwerk - Baukonstruktionen"], "stage": "Betrieb", "title": "Riss im Putz",
     "ifc_guid": CLINIC["wall"], "comment": "Nur optisch, kein Handlungsbedarf."},
    {"guid": "a1b2c3d4-0005-4a00-8000-000000000005", "type": "Störung", "status": "Zurückgenommen", "priority": "Normal",
     "labels": ["440 Starkstromanlagen"], "stage": "Betrieb", "title": "Stromausfall Erdgeschoss (Fehlmeldung)",
     "ifc_guid": CLINIC["building"], "comment": "Doppelte Meldung."},
    {"guid": "a1b2c3d4-0006-4a00-8000-000000000006", "type": "Mangel", "status": "Geschlossen", "priority": "Normal",
     "labels": ["330 Türen, Tore, Fenster, Sonnenschutz"], "stage": "Abnahme", "title": "Türblatt zerkratzt",
     "ifc_guid": CLINIC["door_2"], "comment": None},
    {"guid": "a1b2c3d4-0007-4a00-8000-000000000007", "type": "Störung", "status": "Offen", "priority": "Hoch",
     "labels": ["430 Lufttechnische Anlagen"], "stage": "Betrieb", "title": "Lüftungsgerät AHU-01 Störmeldung",
     "authoring_tool_id": EQUIPMENT_NODE_ID, "comment": None},
]

INVALID = {
    "invalid-unknown-type.bcfzip": dict(VALID[0], guid="b1b2c3d4-0001-4b00-8000-000000000001", type="Clash",
                                        reason="topic_type 'Clash' is not in the extensions."),
    "invalid-unknown-status.bcfzip": dict(VALID[0], guid="b1b2c3d4-0002-4b00-8000-000000000002", status="Active",
                                          reason="topic_status 'Active' is not in the extensions."),
    "invalid-unknown-label.bcfzip": dict(VALID[0], guid="b1b2c3d4-0003-4b00-8000-000000000003", labels=["Architecture"],
                                         reason="topic_label 'Architecture' is not in the extensions."),
    "invalid-done-without-proof.bcfzip": dict(VALID[1], guid="b1b2c3d4-0004-4b00-8000-000000000004", status="Durchgeführt",
                                              reason="Durchgeführt requires a proof document."),
}


def png_1x1() -> bytes:
    """A valid 1x1 PNG (snapshot)."""
    def chunk(kind: bytes, data: bytes) -> bytes:
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    header = struct.pack(">IIBBBBB", 1, 1, 8, 2, 0, 0, 0)
    pixels = zlib.compress(b"\x00\xc0\x40\x40")
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", pixels) + chunk(b"IEND", b"")


def viewpoint_guid(topic: dict) -> str:
    return topic["guid"][:-12] + "f" * 12


def comment_guid(topic: dict) -> str:
    return topic["guid"][:-12] + "c" * 12


def component(topic: dict, version: str) -> str:
    if "ifc_guid" in topic:
        return f'<Component IfcGuid="{topic["ifc_guid"]}" />'
    if version == "3.0":
        return f'<Component><OriginatingSystem>gaeco</OriginatingSystem><AuthoringToolId>{topic["authoring_tool_id"]}</AuthoringToolId></Component>'
    return f'<Component><OriginatingSystem>gaeco</OriginatingSystem><AuthoringToolId>{topic["authoring_tool_id"]}</AuthoringToolId></Component>'


def visinfo(topic: dict, version: str) -> str:
    vp = viewpoint_guid(topic)
    camera = ("<PerspectiveCamera><CameraViewPoint><X>12.5</X><Y>-4.0</Y><Z>6.2</Z></CameraViewPoint>"
              "<CameraDirection><X>-0.6</X><Y>0.7</Y><Z>-0.38</Z></CameraDirection>"
              "<CameraUpVector><X>0</X><Y>0</Y><Z>1</Z></CameraUpVector>"
              "<FieldOfView>60</FieldOfView>" + ("<AspectRatio>1.6</AspectRatio>" if version == "3.0" else "") + "</PerspectiveCamera>")
    return ('<?xml version="1.0" encoding="UTF-8"?>\n'
            f'<VisualizationInfo Guid="{vp}"><Components><Selection>{component(topic, version)}</Selection>'
            '<Visibility DefaultVisibility="true" /></Components>' + camera + '</VisualizationInfo>\n')


def markup_30(topic: dict) -> str:
    labels = "".join(f"<Label>{escape(label)}</Label>" for label in topic["labels"])
    comment = ""
    if topic["comment"]:
        comment = (f'<Comments><Comment Guid="{comment_guid(topic)}"><Date>{DATE}</Date><Author>planer@example.com</Author>'
                   f'<Comment>{escape(topic["comment"])}</Comment><Viewpoint Guid="{viewpoint_guid(topic)}" /></Comment></Comments>')
    return ('<?xml version="1.0" encoding="UTF-8"?>\n<Markup>'
            f'<Header><Files><File IsExternal="true"><Filename>{FILE_NAME}</Filename><Date>{DATE}</Date>'
            f'<Reference>{FILE_NAME}</Reference></File></Files></Header>'
            f'<Topic Guid="{topic["guid"]}" TopicType="{escape(topic["type"])}" TopicStatus="{escape(topic["status"])}">'
            f'<Title>{escape(topic["title"])}</Title><Priority>{escape(topic["priority"])}</Priority>'
            f'<Labels>{labels}</Labels><CreationDate>{DATE}</CreationDate><CreationAuthor>planer@example.com</CreationAuthor>'
            f'<Stage>{escape(topic["stage"])}</Stage><Description>{escape(topic["title"])} (Testdaten bcfMaint)</Description>'
            f'{comment}<Viewpoints><ViewPoint Guid="{viewpoint_guid(topic)}"><Viewpoint>viewpoint.bcfv</Viewpoint>'
            '<Snapshot>snapshot.png</Snapshot></ViewPoint></Viewpoints></Topic></Markup>\n')


def markup_21(topic: dict) -> str:
    labels = "".join(f"<Labels>{escape(label)}</Labels>" for label in topic["labels"])
    comment = ""
    if topic["comment"]:
        comment = (f'<Comment Guid="{comment_guid(topic)}"><Date>{DATE}</Date><Author>planer@example.com</Author>'
                   f'<Comment>{escape(topic["comment"])}</Comment><Viewpoint Guid="{viewpoint_guid(topic)}" /></Comment>')
    return ('<?xml version="1.0" encoding="UTF-8"?>\n<Markup>'
            f'<Header><File IsExternal="true"><Filename>{FILE_NAME}</Filename><Date>{DATE}</Date>'
            f'<Reference>{FILE_NAME}</Reference></File></Header>'
            f'<Topic Guid="{topic["guid"]}" TopicType="{escape(topic["type"])}" TopicStatus="{escape(topic["status"])}">'
            f'<Title>{escape(topic["title"])}</Title><Priority>{escape(topic["priority"])}</Priority>{labels}'
            f'<CreationDate>{DATE}</CreationDate><CreationAuthor>planer@example.com</CreationAuthor>'
            f'<Stage>{escape(topic["stage"])}</Stage><Description>{escape(topic["title"])} (Testdaten bcfMaint)</Description></Topic>'
            f'{comment}<Viewpoints Guid="{viewpoint_guid(topic)}"><Viewpoint>viewpoint.bcfv</Viewpoint>'
            '<Snapshot>snapshot.png</Snapshot></Viewpoints></Markup>\n')


def archive(topics: list[dict], version: str) -> bytes:
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w", zipfile.ZIP_DEFLATED) as zf:
        def add(name: str, data: bytes | str) -> None:
            info = zipfile.ZipInfo(name, date_time=(2026, 11, 8, 10, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            zf.writestr(info, data.encode("utf-8") if isinstance(data, str) else data)

        add("bcf.version", f'<?xml version="1.0" encoding="UTF-8"?>\n<Version VersionId="{version}"'
                           + (' />\n' if version == "3.0" else f'><DetailedVersion>{version}</DetailedVersion></Version>\n'))
        if version == "3.0":
            add("project.bcfp", '<?xml version="1.0" encoding="UTF-8"?>\n<ProjectInfo><Project ProjectId="clinic-testdata">'
                                '<Name>Medical Clinic</Name></Project></ProjectInfo>\n')
        for topic in topics:
            folder = topic["guid"]
            add(f"{folder}/markup.bcf", markup_30(topic) if version == "3.0" else markup_21(topic))
            add(f"{folder}/viewpoint.bcfv", visinfo(topic, version))
            add(f"{folder}/snapshot.png", png_1x1())
    return buffer.getvalue()


def main() -> None:
    target = OUT / "bcfxml"
    target.mkdir(parents=True, exist_ok=True)
    (target / "valid-3.0.bcfzip").write_bytes(archive(VALID, "3.0"))
    (target / "valid-2.1.bcfzip").write_bytes(archive(VALID, "2.1"))
    for name, topic in INVALID.items():
        (target / name).write_bytes(archive([topic], "3.0"))
    (ROOT / "_docker" / "demo" / "requests.bcfzip").write_bytes(archive(VALID, "3.0"))

    samples = {
        "$comment": "Generated by tools/make_testdata.py. Elements of the Medical Clinic.",
        "building": {"name": "Medical Clinic", "ifc_file": FILE_NAME, "global_ids": CLINIC, "equipment_node_id": EQUIPMENT_NODE_ID},
        "valid": [
            {k: v for k, v in t.items() if k != "comment"} | {"expected_link": "ifc_guid" if "ifc_guid" in t else "authoring_tool_id"}
            for t in VALID
        ],
        "invalid_requests": [
            {"case": "unknown topic_type", "topic": {"topic_type": "Clash", "title": "x"}, "status": 400},
            {"case": "unknown label", "topic": {"topic_type": "Störung", "title": "x", "labels": ["Architecture"]}, "status": 400},
            {"case": "unknown stage", "topic": {"topic_type": "Störung", "title": "x", "stage": "Design"}, "status": 400},
            {"case": "title too long", "topic": {"topic_type": "Störung", "title": "x" * 129}, "status": 400},
        ],
        "workflows": [
            {"case": "fault to report", "steps": ["Angenommen", "In Bearbeitung", "upload_proof", "Durchgeführt", "Geschlossen"], "ok": True},
            {"case": "done without acceptance", "steps": ["upload_proof", "Durchgeführt"], "ok": False, "status": 400},
            {"case": "done without proof", "steps": ["Angenommen", "Durchgeführt"], "ok": False, "status": 400},
            {"case": "withdrawal", "steps": ["Angenommen", "Zurückgenommen"], "ok": True},
            {"case": "rejection", "steps": ["Abgelehnt"], "ok": True},
        ],
        "invalid_files": {name: topic["reason"] for name, topic in INVALID.items()},
    }
    (OUT / "bcf-samples.json").write_text(json.dumps(samples, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(f"wrote {len(list(target.iterdir()))} archives and bcf-samples.json")


if __name__ == "__main__":
    main()
