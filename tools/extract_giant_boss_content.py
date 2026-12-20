"""Export 12.4.1 Giant Boss Raid stages, difficulties and reward definitions."""

import argparse
import gzip
import hashlib
import json
from pathlib import Path

TABLES = {
    "COOP_ULTIMATE", "COOP_ULTIMATE_DIFFICULTY", "COOP_ULTIMATE_REWARD", "COOP_ULTIMATE_REWARD_LIMIT",
    "GAME_CONFIG", "STAGE", "COLLECTION_STAGE", "RANDOM_PICK", "MOB_LIST",
}


def read(bundle):
    import UnityPy

    tables = {}
    for asset in UnityPy.load(str(bundle)).objects:
        if asset.type.name not in ("MonoBehaviour", "TextAsset") or (name := asset.peek_name()) not in TABLES:
            continue
        if name in tables:
            raise ValueError(f"Duplicate table {name}")
        tables[name] = asset.read_typetree()
    if missing := TABLES - tables.keys():
        raise ValueError(f"Missing Giant Boss tables: {sorted(missing)}")
    return tables


def rows(tables, key):
    node = tables[key]
    return node["values"] if "values" in node else node["list"]


def export(bundle, output):
    tables = read(bundle)
    raids = rows(tables, "COOP_ULTIMATE")
    difficulties = rows(tables, "COOP_ULTIMATE_DIFFICULTY")
    rewards = rows(tables, "COOP_ULTIMATE_REWARD")
    limits = rows(tables, "COOP_ULTIMATE_REWARD_LIMIT")
    generic_stages = {row["stageId"]: row for row in rows(tables, "STAGE") if row["stageType"] == 41}
    bosses = {row["mobId"] for row in rows(tables, "MOB_LIST")}
    limits_by_id = {row["limitGroup"]: row["maxQty"] for row in limits}
    groups = {row["rewardGroupId"] for row in rewards}
    if len(raids) != len({(row["day"], row["difficulty"], row["userNum"]) for row in raids}):
        raise ValueError("Ambiguous Giant Boss day/difficulty/group")
    if len(raids) != len({row["id"] for row in raids}):
        raise ValueError("Repeated Giant Boss entry identifier")
    if any(row["stageId"] not in generic_stages or row["rewardGroupId"] not in groups or row["mobId"] not in bosses
           for row in raids):
        raise ValueError("Giant Boss stage/reward/monster reference is missing")
    if any(row["limitGroup"] and row["limitGroup"] not in limits_by_id for row in rewards):
        raise ValueError("Giant Boss reward refers to a missing limit")
    for row in raids:
        stage = generic_stages[row["stageId"]]
        if stage["requireTicketType_"] != 2 or stage["requireTicketCount_"] <= 0:
            raise ValueError("Unexpected Giant Boss stage energy rule")
        row["energy"] = stage["requireTicketCount_"]
    pools = {row["rewardRandomPick"] for row in rewards if row["rewardRandomPick"]}
    random_pick = tables["RANDOM_PICK"]
    candidates = {}
    offset = 0
    for key, count in zip(random_pick["keys"], random_pick["counts"], strict=True):
        if key in pools:
            candidates[key] = random_pick["values"][offset:offset + count]
        offset += count
    if offset != len(random_pick["values"]) or set(candidates) != pools:
        raise ValueError("Unresolved Giant Boss reward candidates")
    archive = [row for row in rows(tables, "COLLECTION_STAGE")
               if row["obtainType"] == 2 and row["obtainValue"] == 41]
    keys = ("COOP_ULTIMATE_TEAMSET_COUNT", "COOP_ULTIMATE_BOOST_MAX_COUNT", "COOP_ULTIMATE_BOOST_GOODS",
            "COOP_ULTIMATE_REJOIN", "BONUS_COOP_ULTIMATE_PROB", "BONUS_COOP_ULTIMATE_QTY",
            "BONUS_COOP_ULTIMATE_TIER", "BONUS_COOP_ULTIMATE_GRADE", "BONUS_COOP_ULTIMATE_MASTERY",
            "BONUS_COOP_ULTIMATE_LEVEL")
    timings = {key: tables["GAME_CONFIG"][key] for key in keys}
    source = {"schemaVersion": 2, "sourceVersion": "12.4.1", "sourceBuild": 280093,
              "bundleSha256": hashlib.sha256(bundle.read_bytes()).hexdigest(),
              "raids": raids, "difficulties": difficulties, "rewards": rewards,
              "limits": limits_by_id, "candidates": candidates, "archive": archive, "config": timings}
    payload = (json.dumps(source, ensure_ascii=False, sort_keys=True, separators=(",", ":")) + "\n").encode("utf-8")
    output.write_bytes(gzip.compress(payload, mtime=0))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundle", type=Path)
    parser.add_argument("output", type=Path)
    options = parser.parse_args()
    export(options.bundle, options.output)
