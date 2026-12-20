"""Compare a private reward override with two exported catalogues, without changing any file."""

import argparse
import json
from pathlib import Path


def catalogue(audit):
    by_id = {row["itemId"]: row for row in audit["entries"]}
    if len(by_id) != len(audit["entries"]):
        raise ValueError("duplicate entries[].itemId")
    weights = {row["value"]: row["weight"] for row in audit["pool"]["baseline"]}
    if len(weights) != len(audit["pool"]["baseline"]):
        raise ValueError("duplicate pool.baseline[].value")
    return by_id, weights


def review(config, previous, current):
    before, old = catalogue(previous)
    after, new = catalogue(current)
    changed = [key for key in ("clientVersion", "bundleSha256") if config[key] != current[key]]
    report = {"poolId": config["poolId"], "versionReview": changed,
              "added": sorted(new.keys() - old.keys()), "removed": sorted(old.keys() - new.keys()),
              "candidates": []}
    for i, choice in enumerate(config["candidates"]):
        key = choice["itemId"]
        source, target = before.get(key), after.get(key)
        entry = {"field": f"candidates[{i}].itemId", "itemId": key, "weight": choice["weight"],
                 "name": source and source["nameZh"]}
        if config["poolId"] != 13515:
            entry["status"] = "unsupported-pool"
        elif key not in old or not source:
            entry["status"] = "unknown-original"
        elif key not in new or not target:
            entry["status"] = "missing" if not target else "removed-from-pool"
            entry["possibleNewIds"] = sorted(
                k for k in new.keys() - old.keys() if k in after and source["nameZh"] and
                all(source[field] == after[k][field] for field in ("nameZh", "itemType", "grade")))
        else:
            fields = [k for k in ("nameZh", "itemType", "grade", "useValue", "maxStack", "route")
                      if source[k] != target[k]]
            if old[key] != new[key]:
                fields.append("baselineWeight")
            entry["changedFields"] = fields
            entry["status"] = "review" if fields or changed else "unchanged"
        report["candidates"].append(entry)
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("override", "old_audit", "new_audit"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    result = review(*(json.loads(file.read_bytes()) for file in
                      (args.override, args.old_audit, args.new_audit)))
    print(json.dumps(result, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
