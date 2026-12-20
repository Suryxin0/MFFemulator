"""Rebuild regular uniform collections from the target client's text bundle."""

import argparse
import hashlib
import json
from pathlib import Path

from extract_uniform_content import keyed


def build(tables, source_version, digest):
    items = keyed(tables["ITEM"])
    groups = {}
    for row in keyed(tables["UNIFORM_COLLECTION"]).values():
        group = row["groupId"]
        uniforms = [condition["conditionValue"] for condition in row["conditionList"]
                    if condition["conditionType"] == 0 and condition["conditionValue"] > 0]
        if (group <= 0 or row["themeId"] <= 0 or group in groups or not uniforms or len(set(uniforms)) != len(uniforms)
                or any(items.get(item, {}).get("itemType") != 700 for item in uniforms)):
            raise ValueError(f"Invalid uniform collection requirements for group {group}")
        reward = {"type": row["rewardType"], "value": row["rewardValue"], "quantity": row["rewardQty"]}
        if (reward["type"] not in (3, 4, 100, 300, 307, 700) or reward["quantity"] < 1
                or reward["type"] in (100, 700) and reward["value"] not in items
                or reward["type"] == 700 and items[reward["value"]]["itemType"] != 700):
            raise ValueError(f"Invalid uniform collection reward for group {group}")
        groups[group] = {"theme": row["themeId"], "group": group, "uniforms": uniforms, "reward": reward}
    return {"schemaVersion": 1, "sourceVersion": source_version, "bundleSha256": digest,
            "groups": groups}


def main():
    import UnityPy

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundle", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--version", required=True)
    args = parser.parse_args()
    names = {"ITEM", "UNIFORM_COLLECTION"}
    tables = {}
    for asset in UnityPy.load(str(args.bundle)).objects:
        if asset.type.name == "MonoBehaviour" and (name := asset.peek_name()) in names:
            if name in tables:
                raise ValueError(f"Duplicate source table {name}")
            tables[name] = asset.read_typetree()
    if tables.keys() != names:
        raise ValueError(f"Missing uniform collection tables: {sorted(names - tables.keys())}")
    document = build(tables, args.version, hashlib.sha256(args.bundle.read_bytes()).hexdigest())
    args.output.write_text(json.dumps(document, sort_keys=True, separators=(",", ":")) + "\n", encoding="utf-8", newline="\n")
    print(f"Extracted {len(document['groups'])} standard uniform collection groups")


if __name__ == "__main__":
    main()
