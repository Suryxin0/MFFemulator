"""Export approved historical primary weights only for identical target candidates."""
import argparse
import hashlib
import json
from pathlib import Path

from extract_artifact_content import write_catalog


def build(current, old, digest):
    partition = old["partitions"]["2"]["0"]["0"]
    groups = [g for g in partition["groups"] if g["c1"] == 13 and g["c2"] == 1]
    if len(groups) != 1:
        raise ValueError("missing or ambiguous historical primary group")
    group = groups[0]
    rows = partition["rows"][group["start"]:group["start"] + group["count"]]
    if any(r["cType"] != 2 or r["c1"] != 13 or r["c2"] != 1 or r["type"] != 3 or
           r["min"] != 0 or r["max"] != 0 for r in rows):
        raise ValueError("historical primary selector changed")
    weights = {int(r["value"]): r["prob"] for r in rows}
    if (len(rows) != len(weights) or sum(weights.values()) != 1_000_000 or
            any(w <= 0 for w in weights.values()) or not current["items"] or
            any(set(map(int, item["primary"])) != set(weights) for item in current["items"].values())):
        raise ValueError("historical probabilities do not match every current candidate set")
    return dict(targetVersion=current["sourceVersion"], bundleSha256=current["bundleSha256"],
                mode="historical-compatibility", weightSourceVersion="12.2.0", weightSourceSha256=digest,
                primary=weights)


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--current", required=True, type=Path)
    p.add_argument("--old-probability", required=True, type=Path)
    p.add_argument("--output", required=True, type=Path)
    args = p.parse_args()
    raw = args.old_probability.read_bytes()
    result = build(json.loads(args.current.read_bytes()), json.loads(raw), hashlib.sha256(raw).hexdigest())
    print(write_catalog(args.output, result))
