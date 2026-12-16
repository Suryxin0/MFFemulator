"""Migrate the legacy real ChangeDeck shape using existing neutral starter fields."""

import argparse
import copy
import hashlib
import json
from pathlib import Path


def extract(capture: Path, common_content: Path, output: Path, fixture: Path) -> None:
    raw = capture.read_bytes()
    source = json.loads(raw)
    if source["request"]["plaintext"].split("?", 1)[0] != "ChangeDeck":
        raise ValueError("Expected a real decoded ChangeDeck capture")
    decoded = source["response"]
    if not decoded["decoded"] or decoded["codec"] != "plain":
        raise ValueError("Expected successfully decoded plain JSON response")
    response = json.loads(decoded["plaintext"])
    if response["err"] != 0:
        raise ValueError("Expected successful ChangeDeck response")
    desc = response["desc"]
    common = json.loads(common_content.read_bytes())["info"]
    shape = {name: copy.deepcopy(common.get(name, value)) for name, value in desc.items()
             if name not in {"heroID", "curDeck", "startIdx", "ugi"}}
    if shape["gq"] != {"gqsi": -1, "gqri": -1, "cngq": "0", "gqdata": 0}:
        raise ValueError("Source contains non-neutral guild quest state")
    digest = hashlib.sha256(raw).hexdigest()
    result = {"sourceVersion": "12.2.0", "targetVersion": "12.4.1", "wireShapeSha256": digest,
              "verification": "legacy real capture; current endpoint observed; local client fix acceptance pending",
              "response": {"err": 0, "now": 0, "desc": shape}}
    fields = [part.partition("=")[0] for part in source["request"]["plaintext"].split("?", 1)[1].split("&")]
    checks = {"sourceSha256": digest, "operation": "ChangeDeck", "requestFieldNames": fields,
              "requestArrayLengths": {"heroID": len(desc["heroID"]), "startIdx": len(desc["startIdx"])},
              "responseFieldNames": list(desc), "responseCodec": decoded["codec"]}
    for path, value in [(output, result), (fixture, checks)]:
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--capture", type=Path, required=True)
    parser.add_argument("--common-content", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--fixture", type=Path, required=True)
    args = parser.parse_args()
    extract(args.capture, args.common_content, args.output, args.fixture)
