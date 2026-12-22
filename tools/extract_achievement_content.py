"""Export recurring milestone and permanent achievement rules for the target bundle."""

import argparse
import gzip
import hashlib
import json
from pathlib import Path

from extract_sword_content import read_tables


def rewards(row):
    return [{"type": item["Type"], "value": item["value"], "quantity": item["qty"]}
            for item in row["rewards"]]


def extract(bundle, output, client):
    tables = read_tables(bundle, {"ACHIEVEMENTS", "ACHIEVEMENT_LEVEL"})
    rows = [
        dict(id=row["id"], category=row["categoryId"], group=row["groupId"], activity=row["acheieveType"],
             value1=row["value1"], value2=row["value2"], goal=row["complete"], prerequisite=row["requestId"],
             points=row["acheievePoint"], passPoints=row["passPoint"], rewards=rewards(row))
        for row in tables["ACHIEVEMENTS"]["values"]
        if row["apply"] and row["categoryId"] in (2, 3, 4, 30) and not row["unlockType"]
    ]
    if any(row["category"] == 2 and (row["activity"], row["value1"], row["value2"]) != (20, 1, 0) for row in rows):
        raise ValueError("Unknown weekly task milestone")
    level_table = tables["ACHIEVEMENT_LEVEL"]
    levels = [
        dict(level=row["achievementLv"], points=row["levelStartPoint"],
             reward=None if not row["rewardType"] else
             dict(type=row["rewardType"], value=row["rewardValue"], quantity=row["rewardQty"]))
        for row in level_table.get("values", level_table.get("list"))
    ]
    result = dict(schemaVersion=1, sourceVersion=client, bundleSha256=hashlib.sha256(bundle.read_bytes()).hexdigest(),
                  definitions=sorted(rows, key=lambda row: row["id"]),
                  levels=sorted(levels, key=lambda row: row["level"]))
    body = json.dumps(result, separators=(",", ":"), sort_keys=True, allow_nan=False).encode()
    output.write_bytes(gzip.compress(body + b"\n", mtime=0))
    print(f"{len(rows)} achievement definitions, {len(levels)} achievement levels")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--client", required=True)
    args = parser.parse_args()
    extract(args.bundle, args.output, args.client)
