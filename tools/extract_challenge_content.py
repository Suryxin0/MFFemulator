"""Export static challenge content from the 12.4.1 text bundle."""

import argparse
import base64
import csv
import gzip
import hashlib
import json
from pathlib import Path

from extract_war_content import published_draws
from extract_shadowland_rules import extract_shadowland_quest, extract_shadowland_rules
from extract_cinematic_offers import cinematic_offers
from extract_world_boss_challenge import boss_potential_search, world_boss_rewards


MODE_TABLES = {
    "worldBoss": (
        "WORLD_BOSS", "WORLD_BOSS_SET", "WORLD_BOSS_CONDITION", "WORLD_BOSS_REWARD",
        "WORLD_BOSS_LEVEL", "WORLD_BOSS_MASTER_LEVEL", "WORLD_BOSS_MASTER_BUFF",
        "WORLD_BOSS_HAVE_BONUS", "WORLD_BOSS_EVENT", "WORLD_BOSS_EVENT_DIFFICULTY",
        "WORLD_BOSS_EVENT_REWARD", "WORLD_BOSS_REWARD_TEMP", "BOSS_REWARD_MULTI",
    ),
    "cinematicBattle": (
        "CINEMATIC_BATTLE", "CINEMATIC_BATTLE_LEVEL_SCENE", "CINEMATIC_BATTLE_AI",
        "CINEMATIC_BATTLE_BONUS_REWARD", "CINEMATIC_BATTLE_REWARD",
    ),
    "shadowland": (
        "SHADOWLAND_FLOOR", "SHADOWLAND_STAGE", "SHADOWLAND_REWARD", "SHADOWLAND_INFINITE_REWARD",
        "SHADOWLAND_CHALLENGE_FLOOR", "SHADOWLAND_CH_BATTLE",
    ),
    "zombieSurvival": (
        "ZOMBIE_SURVIVAL", "ZOMBIE_SURVIVAL_UPGRADE", "ZOMBIE_SURVIVAL_SKILL_LOCK",
        "ZOMBIE_SURVIVAL_RANK_REWARD",
    ),
}

TEXT_TABLES = {"SHADOWLAND_FLOOR", "SHADOWLAND_STAGE", "SHADOWLAND_REWARD", "SHADOWLAND_CHALLENGE_FLOOR"}

CONFIG = (
    "NEW_UNLOCK_WORLD_BOSS", "UNLOCK_WORLD_BOSS_HERO", "NEW_RAID_UNLOCK_LEGEND_STAGE",
    "WORLD_BOSS_BONUS_REWARD_ID", "WORLD_BOSS_BONUS_REWARD_COUNT", "RAID_HARD_REWARD_GET_COUNT", "RAID_DECK_LENGTH",
    "DAILYBOSS_RESET_COST_START", "DAILYBOSS_RESET_COST_ADD", "DAILYBOSS_RESET_AUTO_COUNT",
    "WORLD_BOSS_RANK_MAX", "WORLD_BOSS_RANK_DIVISION",
    "WORLD_BOSS_LEGEND_POTENTIAL_SUB", "WORLD_BOSS_LEGEND_HERO_SUB_TIER", "WORLD_BOSS_LEGEND_HERO_SUB_GRADE",
    "WORLD_BOSS_LEGEND_HERO_SUB_AWAKENING", "WORLD_BOSS_LEGEND_HERO_SUB_LEVEL",
    "WORLD_BOSS_MYTHIC_POTENTIAL_SUB", "WORLD_BOSS_MYTHIC_HERO_SUB_TIER", "WORLD_BOSS_MYTHIC_HERO_SUB_GRADE",
    "WORLD_BOSS_MYTHIC_HERO_SUB_AWAKENING", "WORLD_BOSS_MYTHIC_HERO_SUB_LEVEL",
    "CINEMATIC_UNLOCK_STAGE", "CINEMATIC_REWARD_COUNT", "CINEMATIC_NEW_THEME_OPEN_CONDITION",
    "UNLOCK_SHADOW_LAND", "NEW_UNLOCK_SHADOW_LAND", "SHADOWLAND_NORMAL_LAST_FLOOR",
    "SHADOWLAND_CHALLENGE_UNLOCK_FLOOR", "SHADOWLAND_TOKEN_ITEMID", "SHADOWLAND_CLEAR_POINT",
    "SHADOWLAND_AUTO_RELAY_FLOOR", "SHADOWLAND_AUTO_RELAY_SKIP", "SHADOWLAND_STAGE_CHANGE_PRICE",
    "SHADOWLAND_STAGE_CHANGE_PRICE_ADD", "ZOMBIE_UNLOCK_STAGE", "ZOMBIE_UNLOCK_BOSS",
    "ZOMBIE_SURVIVAL_HERO_TIER", "ZOMBIE_SURVIVAL_HERO_LEVEL", "ZOMBIE_SURVIVAL_ACTIVE_SLOT_COUNT",
    "ZOMBIE_SURVIVAL_TOTAL_TEAM_COUNT", "AUTO_ZOMBIE_CLEAR_TICKETS", "AUTO_ZOMBIE_MAX_COUNT",
)


def source_rows(entries, name):
    return entries[name]["values"] if "values" in entries[name] else entries[name]["list"]


def unique_ids(rows, field):
    ids = {row[field] for row in rows}
    if len(ids) != len(rows):
        raise ValueError(f"Duplicate {field}")
    return ids


def write_content(output: Path, content: dict) -> None:
    data = (json.dumps(content, ensure_ascii=False, sort_keys=True, separators=(",", ":")) + "\n").encode("utf-8")
    output.write_bytes(gzip.compress(data, mtime=0))


def export(bundle: Path, output: Path, probabilities: Path, startup: Path, shop: Path, rift_output: Path | None = None,
           mode_outputs: dict[str, Path] | None = None) -> None:
    import UnityPy

    expected = {name for mode in MODE_TABLES.values() for name in mode} | {
        "ACHIEVEMENTS", "GAME_CONFIG", "STAGE", "RANKUP_COMPOSE", "STORY_HIDDEN_DUNGEON_GRADE", "RANDOM_PICK",
        "VIP", "ACTION_ABILITY", "ITEM", "ITEM_PACKAGE", "HERO_POTENTIAL", "HERO_POTENTIAL_SEARCH",
    }
    entries = {}
    for asset in UnityPy.load(str(bundle)).objects:
        if asset.type.name not in ("MonoBehaviour", "TextAsset") or (name := asset.peek_name()) not in expected:
            continue
        if name in entries:
            raise ValueError(f"Duplicate table {name}")
        if name == "HERO_POTENTIAL_SEARCH":
            entries[name] = asset.read().m_Script
        elif name in TEXT_TABLES or name == "VIP":
            text = base64.b64decode(asset.read().m_Script, validate=True).decode("utf-16")
            entries_rows = list(csv.DictReader(text.splitlines(), delimiter="\t"))
            rows = entries_rows if name == "VIP" else [
                {field: int(value) for field, value in row.items()} for row in entries_rows]
            entries[name] = {"values": rows}
        else:
            entries[name] = asset.read_typetree()
    if missing := expected - entries.keys():
        raise ValueError(f"Missing tables: {sorted(missing)}")

    stages = source_rows(entries, "STAGE")
    unique_ids(stages, "stageId")
    stage_types = {row["stageId"]: row["stageType"] for row in stages}
    raids = source_rows(entries, "WORLD_BOSS_SET")
    unique_ids(raids, "RaidId")
    zombie = source_rows(entries, "ZOMBIE_SURVIVAL")
    unique_ids(zombie, "zombieId")
    normal_floors = source_rows(entries, "SHADOWLAND_FLOOR")
    challenge_floors = source_rows(entries, "SHADOWLAND_CHALLENGE_FLOOR")
    unique_ids(normal_floors, "FLOOR_ID")
    unique_ids(challenge_floors, "CHALLENGE_FLOOR_ID")
    stage_groups = {row["STAGE_GROUP"] for row in source_rows(entries, "SHADOWLAND_STAGE")}
    if {floor["STAGE_GROUP"] for floor in normal_floors} != stage_groups:
        raise ValueError("Shadowland floors and stage groups disagree")

    mode_stages = {
        "worldBoss": (unique_ids(raids, "StageId"), {19, 33}),
        "cinematicBattle": (unique_ids(source_rows(entries, "CINEMATIC_BATTLE"), "StageId"), {36}),
        "shadowland": (unique_ids(source_rows(entries, "SHADOWLAND_STAGE"), "STAGE_ID"), {23, 24, 25, 26, 35}),
        "zombieSurvival": (unique_ids(zombie, "stageId"), {69}),
    }
    for mode, (ids, allowed) in mode_stages.items():
        if not ids or any(stage_types.get(stage) not in allowed for stage in ids):
            raise ValueError(f"{mode} refers to a missing or unrelated stage")
    challenge_stage_ids = unique_ids(challenge_floors, "STAGE_ID")
    if any(stage_types.get(stage) != 76 for stage in challenge_stage_ids):
        raise ValueError("Shadowland challenge refers to a missing or unrelated stage")
    mode_stages["shadowland"][0].update(challenge_stage_ids)

    raid_unlock_groups = {row["UnlockValue1"] for row in raids if row["UnlockType"] == 2}
    achievements = source_rows(entries, "ACHIEVEMENTS")
    raid_unlocks = [row for row in achievements
                    if row["apply"] == 1 and row["categoryId"] == 500 and row["groupId"] in raid_unlock_groups]
    if {row["groupId"] for row in raid_unlocks} != raid_unlock_groups:
        raise ValueError("Some World Boss unlock groups lack achievement definitions")

    opening_items = {row["OPEN_PRICE_VALUE"] for row in source_rows(entries, "STORY_HIDDEN_DUNGEON_GRADE")
                     if row["OPEN_PRICE_TYPE"] == 100 and row["OPEN_PRICE_QTY"] > 0}
    material_recipes = [row for row in source_rows(entries, "RANKUP_COMPOSE") if row["grade"] > 1]
    if not opening_items or not opening_items <= unique_ids(material_recipes, "id"):
        raise ValueError("Some Dimension Rift opening items lack compose recipes")

    # The current Dimension Rift uses the 61-type stages already exported by extract_war_content.py.
    with bundle.open("rb") as source:
        provenance = {"sourceVersion": "12.4.1", "sourceBuild": 280093, "schemaVersion": 1,
                      "bundleSha256": hashlib.file_digest(source, "sha256").hexdigest()}
    artifact = dict(provenance)
    artifact["config"] = {field: entries["GAME_CONFIG"][field] for field in CONFIG}
    for mode, tables in MODE_TABLES.items():
        ids, _ = mode_stages[mode]
        artifact[mode] = {name: source_rows(entries, name) for name in tables}
        artifact[mode]["STAGE"] = [row for row in stages if row["stageId"] in ids]
    artifact["worldBoss"]["ACHIEVEMENTS"] = raid_unlocks
    artifact["worldBoss"]["potentialSearch"] = boss_potential_search(source_rows(entries, "HERO_POTENTIAL"), entries["HERO_POTENTIAL_SEARCH"])
    artifact["zombieSurvival"]["ACHIEVEMENTS"] = [row for row in achievements
                                                  if row["apply"] == 1 and row["categoryId"] in (1308, 1309)]
    cinematic = artifact["cinematicBattle"]
    normal_rewards = cinematic["CINEMATIC_BATTLE_REWARD"]
    bonus_rewards = cinematic["CINEMATIC_BATTLE_BONUS_REWARD"]
    cinematic_conditions = {row["ConditionValue"] for row in bonus_rewards if row["ConditionType"] == 4}
    cinematic["ACHIEVEMENTS"] = [row for row in achievements if row["apply"] == 1 and row["id"] in cinematic_conditions]
    if unique_ids(cinematic["ACHIEVEMENTS"], "id") != cinematic_conditions:
        raise ValueError("Some Cinematic Battle reward conditions lack achievement definitions")
    pools = {row["rewardValue"] for row in normal_rewards if row["rewardType"] == 300}
    pools.update(row["RewardValue"] for row in bonus_rewards if row["RewardType"] == 300)
    catalog = json.loads(gzip.decompress(probabilities.read_bytes()))
    if catalog["clientVersion"] != provenance["sourceVersion"] or catalog["clientBuild"] != provenance["sourceBuild"]:
        raise ValueError("Challenge probability catalog belongs to a different client")
    boss = artifact["worldBoss"]
    boss.update(world_boss_rewards(boss["WORLD_BOSS_REWARD"], entries["RANDOM_PICK"], catalog["partitions"]["4"]["0"]["0"],
        entries["GAME_CONFIG"]["WORLD_BOSS_BONUS_REWARD_ID"], boss["WORLD_BOSS_MASTER_LEVEL"]))
    cinematic["probabilityRevision"] = catalog["probVersion"]
    cinematic["draws"] = published_draws(entries["RANDOM_PICK"], catalog["partitions"]["4"]["0"]["0"], pools)
    login = json.loads(startup.read_text(encoding="utf-8-sig"))
    shop_source = json.loads(gzip.decompress(shop.read_bytes()))
    if (login["targetClientVersion"] != provenance["sourceVersion"] or
            shop_source["bundleSha256"] != provenance["bundleSha256"]):
        raise ValueError("Challenge offers belong to a different client or content bundle")
    cinematic["deluxeOffers"] = cinematic_offers(login["responses"]["Login2"]["desc"]["cbGoodsList"],
        shop_source["goods"], entries["ITEM_PACKAGE"], entries["ACTION_ABILITY"])
    artifact["shadowland"].update(extract_shadowland_rules(artifact["shadowland"], source_rows(entries, "VIP"),
        source_rows(entries, "ACTION_ABILITY"), entries["RANDOM_PICK"], catalog["partitions"]["4"]["0"]["0"],
        source_rows(entries, "ITEM")))
    artifact["shadowland"]["quest"] = extract_shadowland_quest(entries["GAME_CONFIG"], entries["RANDOM_PICK"])
    write_content(output, artifact)
    if rift_output is not None:
        write_content(rift_output, dict(provenance, riftStoneRecipes=material_recipes))
    for mode, mode_output in (mode_outputs or {}).items():
        write_content(mode_output, dict(provenance, config=artifact["config"], **{mode: artifact[mode]}))
    print(", ".join(f"{mode}: {len(ids)} stages" for mode, (ids, _) in mode_stages.items()))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--probabilities", type=Path, default=Path("content/12.4.1/official-probability-catalog.json.gz"))
    parser.add_argument("--startup", type=Path, default=Path("content/12.4.1/startup-responses.json"))
    parser.add_argument("--shop", type=Path, default=Path("content/12.4.1/shop-content.json.gz"))
    parser.add_argument("--rift-output", type=Path)
    parser.add_argument("--mode-output", nargs=2, action="append", default=[], metavar=("MODE", "PATH"))
    args = parser.parse_args()
    if invalid := {mode for mode, _ in args.mode_output} - MODE_TABLES.keys():
        parser.error(f"unknown mode: {', '.join(sorted(invalid))}")
    export(args.bundle, args.output, args.probabilities, args.startup, args.shop,
           args.rift_output, {mode: Path(path) for mode, path in args.mode_output})
