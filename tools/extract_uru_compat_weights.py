"""Extract the user-approved 12.2 probability fallback, checking complete 12.4.1 candidate sets."""
import argparse
import hashlib
import json
import os
from pathlib import Path
from tempfile import NamedTemporaryFile


def build(current, old, old_digest):
    # Old captured probability partition 2/0/0, c1=4 (ordinary Uru compose).
    partition = old["partitions"]["2"]["0"]["0"]
    groups = {}
    for group in partition["groups"]:
        if group["c1"] != 4:
            continue
        key = group["c2"]
        if key in groups:
            raise ValueError(f"ambiguous captured probability group {key}")
        rows = partition["rows"][group["start"]:group["start"]+group["count"]]
        groups[key] = [{"id": int(x["value"]), "weight": int(x["prob"])} for x in rows]
    by_pool = {r["pool"]: r for r in current["composeCandidates"]}
    normal = [x for x in current["items"].values() if x["type"] == 108]
    grade6 = {x["id"] for x in current["items"].values() if x["grade"] == 6}
    covered = set()

    def rule(grade, expected, legacy_key):
        matches = [r for r in by_pool.values() if r["grade"] == grade and set(map(int, r["items"])) == expected]
        if len(matches) != 1:
            raise ValueError(f"current pool is missing or ambiguous: {legacy_key}")
        r = matches[0]
        weights = groups[legacy_key]
        if (len(weights) != len(expected) or {x["id"] for x in weights} != expected
                or any(x["weight"] <= 0 for x in weights)
                or sum(x["weight"] for x in weights) != 1_000_000):
            raise ValueError(f"old weight pool does not fully match current candidates: {legacy_key}")
        covered.add(r["pool"])
        return {"pool": r["pool"], "outcomes": weights}

    same = {}
    for item in normal:
        g, ident = item["grade"], item["id"]
        family = (ident // 100) % 1000
        same[ident] = rule(g, {ident, ident + 1} if g < 6 else grade6, g*100+family)
    batch = {}
    for g in sorted({x["grade"] for x in normal}):
        expected = {x["id"] for x in normal if x["grade"] in (g, g+1)} if g < 6 else grade6
        batch[g] = rule(g, expected, g*100)
    if covered != set(by_pool):
        raise ValueError("unassigned current compose pools")
    return dict(targetVersion=current["sourceVersion"], bundleSha256=current["bundleSha256"],
                weightSourceVersion="12.2.0", weightSourceSha256=old_digest,
                mode="historical-compatibility", same=same, batch=batch)


def extract(current_path, probability_path, output):
    raw = probability_path.read_bytes()
    result = build(json.loads(current_path.read_bytes()), json.loads(raw), hashlib.sha256(raw).hexdigest())
    output.parent.mkdir(parents=True, exist_ok=True)
    with NamedTemporaryFile(dir=output.parent, delete=False) as f:
        f.write((json.dumps(result, separators=(",", ":")) + "\n").encode())
        temp = f.name
    try:
        os.replace(temp, output)
    finally:
        Path(temp).unlink(missing_ok=True)
    print(len(result["same"]), len(result["batch"]), hashlib.sha256(output.read_bytes()).hexdigest())


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--current", type=Path, required=True)
    p.add_argument("--old-probability", type=Path, required=True)
    p.add_argument("--output", type=Path, required=True)
    args = p.parse_args()
    extract(args.current, args.old_probability, args.output)
