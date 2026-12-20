"""Bind Alliance Shop BOX outcomes to exact matches in the public odds catalog."""

import argparse
import gzip
import hashlib
import json
from pathlib import Path

from extract_artifact_content import multimap
from extract_alliance_content import local_equal_draw
from extract_shop_content import match_odds
from extract_sword_content import read_tables


def export(bundle: Path, probabilities: Path, output: Path) -> None:
    tables = read_tables(bundle, {"ITEM", "RANDOM_PICK", "ITEM_TERM", "ACTION_ABILITY"})
    boxes = {row["itemID"]: row["useValue"] for row in tables["ITEM"]["values"] if row["itemType"] == 300}
    candidates = multimap(tables["RANDOM_PICK"])
    with gzip.open(probabilities, "rt", encoding="utf-8") as stream:
        public = json.load(stream)
    partition = public["partitions"]["4"]["0"]["0"]
    if partition["probVersion"] != public["probVersion"]:
        raise ValueError("Version mismatch in the Alliance Shop odds partition")

    aliases = {1041: 1802, 1130: 1808}
    results = {}
    for box, group_id in aliases.items():
        groups = [partition["rows"][group["start"]:group["start"] + group["count"]]
                  for group in partition["groups"] if group["c2"] == group_id]
        odds = match_odds(candidates[boxes[box]], groups)
        if not odds:
            raise ValueError(f"Public outcomes for Alliance Shop box {box} are missing or ambiguous")
        results[box] = odds

    local_boxes = (1126, 1129)
    results.update((box, local_equal_draw(candidates[boxes[box]])) for box in local_boxes)

    experience = {}
    for row in tables["ITEM_TERM"]["values"]:
        group = row["termItemValue"]
        if row["termItemType"] != 500 or group not in (50010, 50011):
            continue
        ability, = [entry for entry in tables["ACTION_ABILITY"]["values"] if entry["groupId"] == group]
        experience[group] = {"group": group, "effect": ability["abilityId"], "duration": row["time"],
                             "multiplierPercent": round(ability["_param0"]["value"] * 100)}
    if experience.keys() != {50010, 50011}:
        raise ValueError("Missing Alliance Shop experience terms")

    output.write_text(json.dumps({
        "sourceVersion": public["clientVersion"],
        "bundleSha256": hashlib.sha256(bundle.read_bytes()).hexdigest(),
        "probabilityRevision": public["probVersion"],
        "publicGroups": aliases,
        "localEqualDraws": local_boxes,
        "experienceTerms": experience,
        "draws": results,
    }, indent=2, sort_keys=True) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundle", type=Path)
    parser.add_argument("probabilities", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    export(args.bundle, args.probabilities, args.output)
