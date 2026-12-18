"""Build a versioned, read-only probability catalog from a completed capture.

No network access. The export keeps only probability response fields, never
the original request, identities, session keys, addresses or unrelated data.
"""
from __future__ import annotations

import argparse
import gzip
import hashlib
import json
import re
from collections import defaultdict
from pathlib import Path
from urllib.parse import parse_qs

TARGET = "12.4.1"
ROW_FIELDS = ("prob", "min", "max", "cType", "format", "type", "value", "c1", "c2")
DIMENSIONS = ("categoryType", "category1", "category2")
GENERAL = {(4, 0, 0), (3, 0, 0)}


def sha(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def strictly_unsigned(value) -> bool:
    return type(value) is int and value >= 0


def stable_json(obj) -> bytes:
    return (json.dumps(obj, ensure_ascii=False, sort_keys=True, separators=(",", ":"), allow_nan=False) + "\n").encode("utf-8")


def envelope(snapshot: dict, operation: str) -> dict:
    response = json.loads(snapshot["response"]["plaintext"])
    if response.get("err") != 0 or type(response["err"]) is not int or not isinstance(response["desc"], dict):
        raise ValueError(f"{operation} did not return a successful response")
    desc = response["desc"]
    if desc.get("update") != 1 or type(desc["update"]) is not int:
        raise ValueError(f"{operation} was not a fresh full response")
    if not isinstance(desc["probVersion"], str) or not re.fullmatch(r"[0-9]+", desc["probVersion"]):
        raise ValueError(f"{operation} has no usable probability revision")
    if not isinstance(desc["nslc"], list) or any(not strictly_unsigned(x) for x in desc["nslc"]):
        raise ValueError(f"{operation} has unsupported nslc metadata")
    return desc


def partition(query: str) -> tuple[int, int, int]:
    pairs = parse_qs(query, keep_blank_values=True)
    fields = [pairs.get(k) for k in DIMENSIONS]
    if any(x is None or len(x) != 1 or not re.fullmatch(r"[0-9]+", x[0]) for x in fields):
        raise ValueError("invalid probability dimensions")
    return tuple(int(x[0]) for x in fields)


def probability_rows(desc: dict, key: tuple[int, int, int]) -> tuple[list, list]:
    if not isinstance(desc["probInfo"], list) or not desc["probInfo"]:
        raise ValueError(f"partition {key} has no rows")
    rows = []
    groups = []
    seen = set()
    for row in desc["probInfo"]:
        if set(row) != set(ROW_FIELDS) or any(type(row[k]) is not int for k in ROW_FIELDS if k != "value"):
            raise ValueError(f"partition {key} row shape changed")
        value = row["value"]
        if (not isinstance(value, str) or not re.fullmatch(r"[A-Za-z0-9_.-]{1,200}", value)
                or row["prob"] < 0 or row["min"] > row["max"]
                or row["cType"] != key[0] or (key[1] != 0 and row["c1"] != key[1])):
            raise ValueError(f"partition {key} row identity, probability or range changed")
        pair = (row["c1"], row["c2"])
        if not groups or (groups[-1]["c1"], groups[-1]["c2"]) != pair:
            if pair in seen:
                raise ValueError(f"partition {key} has non-contiguous groups")
            seen.add(pair)
            groups.append({"c1": pair[0], "c2": pair[1], "start": len(rows), "count": 0, "probSum": 0})
        groups[-1]["count"] += 1
        groups[-1]["probSum"] += row["prob"]
        rows.append({k: row[k] for k in ROW_FIELDS})
    return rows, groups


def build(manifest_path: Path, client_version: str, version_code: int) -> dict:
    if client_version != TARGET or version_code <= 0:
        raise ValueError("requires device-confirmed target version 12.4.1 and build")
    manifest = json.loads(manifest_path.read_bytes())
    if manifest.get("outcome") != "completed" or manifest.get("decoded") is not True:
        raise ValueError("capture is not complete and decoded")
    pcap = Path(manifest["pcap"])
    digest = sha(pcap)
    if digest != manifest["pcap_sha256"].lower():
        raise ValueError("PCAP digest mismatch")
    decoded = Path(manifest["private_directory"]) / "decoded"
    partitions = {}
    categories = None
    for path in sorted(decoded.glob("*.json")):
        raw = path.read_bytes()
        snapshot = json.loads(raw)
        request = snapshot.get("request", {}).get("plaintext")
        if not isinstance(request, str):
            continue
        operation, sep, query = request.partition("?")
        if operation not in {"GetProbInfo", "GetProbCategory"} or not sep:
            continue
        desc = envelope(snapshot, operation)
        source = {"transaction": snapshot["number"], "decodedSha256": hashlib.sha256(raw).hexdigest()}
        if not strictly_unsigned(source["transaction"]) or not source["transaction"]:
            raise ValueError("invalid capture transaction number")
        if operation == "GetProbCategory":
            ids = desc["category"]
            if (categories is not None or not isinstance(ids, list) or not ids
                    or any(not strictly_unsigned(x) or x == 0 for x in ids) or len(ids) != len(set(ids))):
                raise ValueError("invalid or repeated lobby category listing")
            categories = {"ids": ids, "probVersion": desc["probVersion"], "update": desc["update"],
                          "nslc": desc["nslc"], "source": source}
            continue
        key = partition(query)
        if key in partitions:
            raise ValueError(f"duplicate probability partition {key}")
        rows, groups = probability_rows(desc, key)
        partitions[key] = dict(zip(DIMENSIONS, key)) | {
            "probVersion": desc["probVersion"], "update": desc["update"], "nslc": desc["nslc"], "source": source,
            "row_count": len(rows), "group_count": len(groups), "groups": groups, "rows": rows,
        }

    if not categories:
        raise ValueError("no fresh authoritative lobby category list")
    required = {(2, item, 0) for item in categories["ids"]} | GENERAL
    missing = sorted(required - partitions.keys())
    if missing:
        raise ValueError(f"missing advertised or general probability partitions: {missing}")
    rev = categories["probVersion"]
    if any(part["probVersion"] != rev for part in partitions.values()):
        raise ValueError("the probability revision changed during capture")
    nested = defaultdict(lambda: defaultdict(dict))
    for (kind, category, sub), data in sorted(partitions.items()):
        nested[str(kind)][str(category)][str(sub)] = data
    result = {
        "schema_version": 1, "catalog_kind": "official_probability_responses",
        "clientVersion": client_version, "clientBuild": version_code, "probVersion": rev,
        "source": {"kind": "complete-native-capture", "session": manifest["session_tag"],
                   "pcapSha256": digest, "capturedAtUnix": manifest["completed_at"]},
        "lobbyCategories": categories,
        "policy": {"raw_row_values_preserved": True, "probability_normalization_enabled": False,
                   "random_selection_enabled": False},
        "response_count": len(partitions), "row_count": sum(x["row_count"] for x in partitions.values()),
        "group_count": sum(x["group_count"] for x in partitions.values()),
        "partition_order": [dict(zip(DIMENSIONS, key)) for key in sorted(partitions)], "partitions": nested,
    }
    result["content_sha256"] = hashlib.sha256(stable_json(result)).hexdigest()
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("manifest", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--client-version", required=True)
    parser.add_argument("--version-code", type=int, required=True)
    args = parser.parse_args()
    try:
        catalog = build(args.manifest, args.client_version, args.version_code)
        with args.output.open("xb") as stream:
            stream.write(gzip.compress(stable_json(catalog), mtime=0))
    except (OSError, ValueError, KeyError, TypeError):
        raise SystemExit("Catalog creation failed; check session completeness, version, hashes and row schema.") from None
    print("Partitions:", catalog["response_count"], "rows:", catalog["row_count"],
          "groups:", catalog["group_count"], "revision:", catalog["probVersion"])


if __name__ == "__main__":
    main()
