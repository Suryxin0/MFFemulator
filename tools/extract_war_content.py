"""Export 12.4.1 battle and scenario rules without account state."""

import argparse
import base64
import csv
import gzip
import hashlib
import json
from pathlib import Path

from extract_hero_growth_content import initial_hero
from extract_artifact_content import multimap
from extract_shop_content import outcome

TABLES = {
    "BURNING_POINT", "STAGE", "STAGE_FIRST_CLEAR_REWARD", "STAGE_CLEAR_REWARD", "STAGE_INFO",
    "DISPATCH_ACHIEVEMENT", "DISPATCH_SLOT", "DISPATCH_TIME", "DISPATCH_TIME_MIN",
    "DISPATCH_GROWTH_SCORE", "DISPATCH_LEVEL", "DISPATCH_REWARD",
    "FARMING_STAGE", "FARMING_REWARD", "FARMING_MISSION", "FARMING_SCHEDULE", "FARMING_HERO_PICK_LIST",
    "EPIC_QUEST_SET", "EPIC_QUEST", "EPIC_RESEARCH", "HERO_GET_CONDITION",
    "EPIC_COLLECTION", "EPIC_COLLECTION_REWARD", "EPIC_COLLECTION_PROB_GET", "EPIC_COLLECTION_PROB_PARTS",
    "DYNAMIC_STORY", "DYNAMIC_CHAPTER", "DYNAMIC_EPISODE", "DYNAMIC_REWARD", "DYNAMIC_TEAM",
    "ACHIEVEMENTS", "HERO_LIST", "HERO_EQUIPMENT", "GAME_CONFIG", "RANDOM_PICK", "SPECIAL_ICON",
    "MACHINE_ITEMSTORE_LIST", "STORY_COMBINE", "STORY_COMPOSE", "STORY_CLEAR_REWARD_CONDITION", "STORY_HERO_SYNERGY",
    "STORY_HIDDEN", "STORY_HIDDEN_DUNGEON_GRADE", "STORY_HIDDEN_DUNGEON_GROUP", "STORY_HIDDEN_DUNGEON_INFO",
    "STORY_HIDDEN_REWARD", "STORY_HIDDEN_REWARD_FIRST", "STORY_HIDDEN_REWARD_ACHIEVE",
}


def published_draws(table, partition, pools):
    candidates = multimap(table, pools)
    draws = {}
    for group in partition["groups"]:
        pool = group["c2"]
        if pool not in pools:
            continue
        start = group["start"]
        rows = partition["rows"][start:start + group["count"]]
        static = {(row["Type"], row["value"], row["qty"]): row for row in candidates[pool]}
        if sum(row["prob"] for row in rows) != 1_000_000 or len(static) != len(candidates[pool]):
            raise ValueError(f"Invalid reward pool {pool}")
        choices = []
        for row in rows:
            value = int(row["value"])
            quantity = row["min"]
            # The public item identifier for the gold resource is 1.
            key = (3, 0, quantity) if value == 1 else (100, value, quantity)
            if (row["type"] != 2 or row["format"] != 3 or row["max"] != quantity
                    or quantity <= 0 or row["prob"] < 0 or key not in static):
                raise ValueError(f"Unresolved public outcome in pool {pool}")
            choices.append(dict(outcome(static.pop(key)), weight=row["prob"]))
        draws[str(pool)] = choices
    if len(draws) != len(pools):
        raise ValueError("Some requested pools are missing from the probability catalog")
    return draws


def export(bundle: Path, output: Path, probabilities: Path) -> None:
    import UnityPy

    tables = {}
    store_levels = None
    for asset in UnityPy.load(str(bundle)).objects:
        if asset.type.name == "TextAsset" and asset.peek_name() == "MACHINE_ITEMSTORE":
            data = base64.b64decode(asset.read().m_Script).decode("utf-16-le")
            store_levels = [{k: int(v) for k, v in row.items()}
                            for row in csv.DictReader(data.splitlines(), delimiter="\t") if row["LEVEL"]]
        if asset.type.name == "MonoBehaviour" and asset.peek_name() in TABLES:
            tree = asset.read_typetree()
            name = tree["m_Name"]
            if name in tables:
                raise ValueError(f"Duplicate table {name}")
            tables[name] = tree
    if tables.keys() != TABLES:
        raise ValueError(f"Missing tables: {sorted(TABLES - tables.keys())}")

    def rows(name):
        table = tables[name]
        return table["values"] if "values" in table else table["list"]

    episode_stages = {row["stageId"] for row in rows("DYNAMIC_EPISODE") if row["stageId"]}
    stages = sorted((row for row in rows("STAGE")
                     if row["stageType"] in (28, 45, 54, 61) or row["stageId"] in episode_stages or row["epicQuestGroupId"] > 0),
                    key=lambda row: row["stageId"])
    ids = {row["stageId"] for row in stages}
    if len(ids) != len(stages):
        raise ValueError("Duplicate battle stage identity")
    if not episode_stages <= ids or any(row["stageId"] not in ids
                                       for row in rows("FARMING_STAGE") + rows("DISPATCH_ACHIEVEMENT")):
        raise ValueError("Mode references a missing stage")
    missions = {row["id"]: row for row in rows("ACHIEVEMENTS")}
    mission_ids = {row["achieveId"] for row in rows("DISPATCH_ACHIEVEMENT")}
    mission_ids.update(row["id"] for row in rows("EPIC_QUEST"))
    if not mission_ids <= missions.keys():
        raise ValueError("Mode references a missing achievement")
    artifact = {"sourceVersion": "12.4.1", "sourceBuild": 280093,
                "bundleSha256": hashlib.sha256(bundle.read_bytes()).hexdigest()}
    for name in sorted(TABLES - {"STAGE", "STAGE_INFO", "STAGE_CLEAR_REWARD",
                                  "STAGE_FIRST_CLEAR_REWARD", "ACHIEVEMENTS", "HERO_LIST", "HERO_EQUIPMENT", "GAME_CONFIG",
                                  "RANDOM_PICK", "MACHINE_ITEMSTORE_LIST"}):
        artifact[name] = rows(name)
    artifact["STAGE"] = stages
    artifact["BURNING_CONFIG"] = {field: tables["GAME_CONFIG"][field] for field in
                                  ("BURNING_MAX_REGEN_POINT", "BURNING_REGEN_POINT", "BURNING_REGEN_TIME",
                                   "BURNING_POINT_MAX", "BURNING_STAGE_TYPE")}
    artifact["ACHIEVEMENTS"] = [missions[mission] for mission in sorted(mission_ids)]
    artifact["STAGE_INFO"] = [row for row in rows("STAGE_INFO") if row["levelScriptId"] in ids]
    artifact["STAGE_FIRST_CLEAR_REWARD"] = [row for row in rows("STAGE_FIRST_CLEAR_REWARD") if row["stageId"] in ids]
    artifact["STAGE_CLEAR_REWARD"] = {
        str(key): row for key, row in zip(tables["STAGE_CLEAR_REWARD"]["keys"], rows("STAGE_CLEAR_REWARD"), strict=True)
        if key // 10 in ids
    }
    starter_ids = {row["epicHeroId"] for row in rows("EPIC_QUEST_SET")} - {0}
    heroes = {row["heroId"]: row for row in rows("HERO_LIST") if row["heroId"] in starter_ids}
    if starter_ids != heroes.keys():
        raise ValueError("Epic quest refers to a missing starter hero")
    artifact["EPIC_HEROES"] = {str(key): initial_hero(row, rows("HERO_EQUIPMENT")) for key, row in heroes.items()
                              if row["grade"] == 1 and row["uniformGroupId"] == 0}
    artifact["epicStarterChoices"] = {
        str(key): {str(key): dict(fragment=row["heroMapId"], refund=row["heroMapRefundCount"])}
        for key, row in heroes.items() if row["grade"] > 1 and row["uniformGroupId"] == 0
    }
    roster = {row["heroId"]: row for row in rows("HERO_LIST")}
    hero_groups = {row["groupId"] for row in roster.values() if row["isVisible"]}
    conditional_heroes = multimap(tables["HERO_GET_CONDITION"])
    for group, conditions in conditional_heroes.items():
        reward_ids = {row["rewardHeroId"] for row in conditions}
        if len(reward_ids) != 1:
            raise ValueError(f"Ambiguous additional hero reward for group {group}")
        reward = roster[next(iter(reward_ids))]
        if (reward["uniformGroupId"] != 0 or reward["grade"] != 1 or not reward["isVisible"]
                or any(row["groupId"] != group or row["conditionHeroGroup"] not in hero_groups for row in conditions)):
            raise ValueError(f"Invalid additional hero rule for group {group}")
    artifact["DISPATCH_HERO_TRAITS"] = {
        str(row["heroId"]): [row["classType"], row["stGender"], row["stCamps"], row["species"], *row["abilitys"]]
        for row in rows("HERO_LIST")
    }
    artifact["FARMING_CONFIG"] = {field: tables["GAME_CONFIG"][field] for field in
                                  ("FARMING_REWARD_CHANGE_GOLD", "FARMING_REWARD_CHANGE_GOLD_ADD",
                                   "FARMING_HERO_DAILY_GET_COUNT", "HIDDEN_TICKET_ITEMID",
                                   "FARMING_REWARD_CHANGE_GOLD_COUNT", "FARMING_REWARD_CHANGE_CASH",
                                   "FARMING_REWARD_CHANGE_CASH_ADD")}
    catalog = json.loads(gzip.decompress(probabilities.read_bytes()))
    if catalog["clientVersion"] != artifact["sourceVersion"] or catalog["clientBuild"] != artifact["sourceBuild"]:
        raise ValueError("Story-box probability catalog belongs to a different client")
    artifact["storyBoxProbabilityRevision"] = catalog["probVersion"]
    story_partition = catalog["partitions"]["2"]["17"]["0"]
    artifact["storyBoxDraws"] = published_draws(tables["RANDOM_PICK"], story_partition,
                                                {group["c2"] for group in story_partition["groups"]})
    hidden_pools = {row["randomPickId"] for row in rows("FARMING_REWARD") if row["clearType"] == 2}
    artifact["dimensionHiddenDraws"] = published_draws(tables["RANDOM_PICK"], catalog["partitions"]["4"]["0"]["0"],
                                                       hidden_pools)
    hidden_story_pools = {row["rewardValue"] for table in ("STORY_HIDDEN_REWARD", "STORY_HIDDEN_REWARD_FIRST",
                                                          "STORY_HIDDEN_REWARD_ACHIEVE")
                          for row in rows(table) if row["rewardType"] == 300}
    artifact["hiddenStoryDraws"] = published_draws(tables["RANDOM_PICK"], catalog["partitions"]["4"]["0"]["0"],
                                                    hidden_story_pools)
    artifact["storyHiddenUnlockStage"] = tables["GAME_CONFIG"]["STORY_HIDDEN_UNLOCK"]
    artifact["storyCombineMaximum"] = tables["GAME_CONFIG"]["STORY_REWARD_COMBINE_MAX"]
    artifact["storyComposeMaximum"] = tables["GAME_CONFIG"]["STORY_COMPOSE_MAX"]
    if not store_levels:
        raise ValueError("Missing dispatch store levels")
    artifact["storeLevels"] = store_levels
    artifact["storeGaugeMaximum"] = tables["GAME_CONFIG"]["ITEMSTORE_SPECIAL_GAUGE"]
    partition = catalog["partitions"]["2"]["7"]["0"]
    grouped = {}
    for row in rows("MACHINE_ITEMSTORE_LIST"):
        grouped.setdefault((row["type"] + 1) * 100 + row["groupId"], []).append(row)
    store_goods = []
    for group in partition["groups"]:
        start = group["start"]
        odds = partition["rows"][start:start + group["count"]]
        if sum(x["prob"] for x in odds) != 1_000_000:
            raise ValueError("Invalid Dispatch store probability sum")
        for row, weight in zip(grouped.pop(group["c2"]), odds, strict=True):
            if row["itemId"] != int(weight["value"]) or row["itemQty"] != weight["min"] or weight["min"] != weight["max"]:
                raise ValueError("Dispatch store candidate does not match the published row")
            store_goods.append(dict(row, weight=weight["prob"]))
    if grouped:
        raise ValueError("Unmatched Dispatch store probability group")
    artifact["storeGoods"] = store_goods
    extra_pools = {row["randomPickId"] for row in rows("DISPATCH_REWARD") if row["randomPickId"] > 0}
    extra_pools.update(row["rewardPick"] for row in rows("STORY_CLEAR_REWARD_CONDITION"))
    extra_pools.update((1068, 13010, 13515))
    artifact["warCandidates"] = multimap(tables["RANDOM_PICK"], extra_pools)
    convert = catalog["partitions"]["2"]["16"]["0"]
    artifact["storyPieceConversion"] = convert["rows"]
    payload = (json.dumps(artifact, ensure_ascii=False, sort_keys=True, separators=(",", ":")) + "\n").encode("utf-8")
    output.write_bytes(gzip.compress(payload, compresslevel=9, mtime=0))
    print(f"{len(ids)} stages, {len(mission_ids)} achievement definitions")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--probabilities", type=Path, default=Path("content/12.4.1/official-probability-catalog.json.gz"))
    args = parser.parse_args()
    export(args.bundle, args.output, args.probabilities)
