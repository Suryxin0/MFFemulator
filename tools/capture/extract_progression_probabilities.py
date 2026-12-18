"""Offline adaptation of openmff's GetProbInfo catalog extractor.

Reads pre-existing decoded exports and version evidence only. Emits selected
published probability rows, not packets, identities, or a gameplay config.
"""

from __future__ import annotations

import argparse
import hashlib
import json
from collections import defaultdict
from pathlib import Path
from urllib.parse import parse_qs


TARGET = "12.4.1"
CORE = {1: "card-upgrade-quality", 2: "card-conversion-quality",
        14: "card-options", 15: "card-refinement"}
PAGES = CORE | {5: "special-equipment-options"}
NUMERIC_FIELDS = ("prob", "min", "max", "cType", "format", "type", "c1", "c2")


def verified_bytes(base: Path, source: dict) -> bytes:
    raw = (base / source["file"]).read_bytes()
    if hashlib.sha256(raw).hexdigest() != source["sha256"].lower():
        raise ValueError("input SHA-256 differs from the evidence manifest")
    return raw


def extract(raw: bytes) -> tuple[int, dict] | None:
    snapshot = json.loads(raw)
    operation, sep, params = snapshot["request"]["plaintext"].partition("?")
    if not sep or operation != "GetProbInfo":
        return None
    query = parse_qs(params)
    dims = [query.get(k, []) for k in ("categoryType", "category1", "category2")]
    if any(len(x) != 1 or not x[0].isascii() or not x[0].isdecimal() for x in dims):
        raise ValueError("invalid or ambiguous probability page identifiers")
    kind, page, subpage = (int(x[0]) for x in dims)
    if kind != 2 or subpage != 0 or page not in PAGES:
        return None
    response = json.loads(snapshot["response"]["plaintext"])
    if type(response.get("err")) is not int or response["err"] != 0:
        raise ValueError(f"probability page {page} is not a successful response")
    desc = response["desc"]
    version = desc["probVersion"]
    if not isinstance(version, str) or not version.isascii() or not version.isdecimal():
        raise ValueError(f"probability page {page} has no usable probVersion")
    groups = defaultdict(list)
    for row in desc["probInfo"]:
        if any(type(row.get(k)) is not int for k in NUMERIC_FIELDS) or row["prob"] < 0 or row["min"] > row["max"]:
            raise ValueError(f"probability page {page} has an invalid numeric row")
        value = row.get("value")
        if not isinstance(value, str) or not value or not value.isascii() or any(
            not (c.isalnum() or c in "_-.") for c in value
        ):
            raise ValueError(f"probability page {page} has an invalid result identifier")
        if (row["cType"], row["c1"]) != (kind, page):
            raise ValueError(f"probability page {page} contains another category")
        groups[row["c2"]].append({k: row[k] for k in NUMERIC_FIELDS} | {"value": value})
    if not groups:
        raise ValueError(f"probability page {page} is empty; do not use an update-only reply")
    return page, {
        "label": PAGES[page], "probVersion": version, "category": [kind, page, subpage],
        "groups": [{"c2": group, "probTotal": sum(r["prob"] for r in rows), "rows": rows}
                   for group, rows in sorted(groups.items())],
    }


def build(manifest_path: Path) -> dict:
    manifest = json.loads(manifest_path.read_bytes())
    if manifest.get("clientVersion") != TARGET:
        raise ValueError("evidence must come from the target 12.4.1 client")
    source_version = manifest["versionEvidence"]
    verified_bytes(manifest_path.parent, source_version)
    pages = {}
    for source in manifest["snapshots"]:
        result = extract(verified_bytes(manifest_path.parent, source))
        if result is None:
            continue
        page, report = result
        if page in pages:
            raise ValueError(f"duplicate evidence for probability page {page}")
        pages[page] = report | {"snapshotSha256": source["sha256"].lower()}
    if not pages:
        raise ValueError("no selected successful probability pages")
    return {
        "kind": "offline-probability-evidence-not-gameplay-config",
        "recordedClientVersion": TARGET,
        "versionEvidenceSha256": source_version["sha256"].lower(),
        "versionReviewRequired": True,
        "missingComicCardPages": sorted(CORE.keys() - pages.keys()),
        "pages": pages,
    }


def main() -> None:
    args = argparse.ArgumentParser(description=__doc__)
    args.add_argument("manifest", type=Path)
    args.add_argument("output", type=Path)
    params = args.parse_args()
    try:
        report = build(params.manifest)
        with params.output.open("x", encoding="utf-8", newline="\n") as stream:
            json.dump(report, stream, ensure_ascii=False, indent=2)
            stream.write("\n")
    except (KeyError, TypeError, ValueError, OSError):
        raise SystemExit("Evidence review failed; check the versions, file hashes and response structure.") from None
    print("Pages:", sorted(report["pages"]), "missing comic-card pages:", report["missingComicCardPages"])


if __name__ == "__main__":
    main()
