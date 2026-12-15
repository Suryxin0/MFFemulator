"""Assemble successful Login/Login2 responses from one decoded game session."""

import argparse
import hashlib
import json
from pathlib import Path


def export(decoded: Path, output: Path, version: str, tutorial_completed: bool) -> dict:
    operations = {}
    source_files = []
    sessions = set()
    for path in sorted(decoded.glob("*.json")):
        raw = path.read_bytes()
        record = json.loads(raw)
        request = record.get("request", {})
        response = record.get("response", {})
        if not request.get("decoded") or not response.get("decoded"):
            continue
        operation = request.get("plaintext", "").split("?", 1)[0].split("&", 1)[0]
        if operation not in {"Login", "Login2"}:
            continue
        payload = json.loads(response["plaintext"])
        if payload.get("err") != 0 or not isinstance(payload.get("desc"), dict):
            continue
        session = request.get("_header_session")
        if not session:
            raise ValueError("Login response has no corresponding session")
        sessions.add(session)
        if operation in operations and operations[operation]["response"] != payload:
            raise ValueError("Multiple different Login snapshots; select a single login capture")
        operations[operation] = {"response": payload}
        source_files.append({"file": path.name, "sha256": hashlib.sha256(raw).hexdigest(),
                             "operation": operation})
    if sessions and len(sessions) != 1:
        raise ValueError("Decoded directory mixes multiple sessions")
    if set(operations) != {"Login", "Login2"}:
        raise ValueError("Complete successful Login and Login2 responses are both required")
    login = operations["Login"]["response"]["desc"]
    for name in ("accountInfo", "ugi", "heroList", "inventory", "tutorials", "stagePlayInfo"):
        if name not in login:
            raise ValueError(f"Login is missing {name}")
    if "cardContents" not in operations["Login2"]["response"]["desc"]:
        raise ValueError("Login2 is missing cardContents")
    result = {"clientVersion": version,
              "profile": {"tutorial_completed": tutorial_completed},
              "scope": "captured login snapshot; not a complete export of every server module",
              "sources": source_files, "operations": operations}
    output.parent.mkdir(parents=True, exist_ok=True)
    with output.open("x", encoding="utf-8") as stream:
        json.dump(result, stream, ensure_ascii=False, indent=2)
        stream.write("\n")
    return {"output": str(output), "clientVersion": version,
            "operations": sorted(operations), "heroes": len(login["heroList"]),
            "inventoryRecords": len(login["inventory"]),
            "sha256": hashlib.sha256(output.read_bytes()).hexdigest()}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--decoded", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--version", required=True)
    parser.add_argument("--tutorial-completed", action="store_true")
    args = parser.parse_args()
    print(json.dumps(export(args.decoded, args.output, args.version, args.tutorial_completed)))
