"""Export rules for alliances and their battle modes from the 12.4.1 text bundle."""

import argparse
import base64
import csv
import gzip
import hashlib
import json
from pathlib import Path

from extract_war_content import published_draws
from extract_artifact_content import multimap
from extract_shop_content import outcome

TABLES = {
    "STAGE", "STAGE_INFO", "MOB_LIST", "RANDOM_PICK", "ALLIANCE_BATTLE",
    "ALLIANCE_BATTLE_SCORE_REWARD", "ALLIANCE_BATTLE_RANK_REWARD",
    "ALLIANCE_BATTLE_DODGE_SCORE", "INFINITY_CHALLENGE", "ALLIANCE_LEVEL", "ALLIANCE_SHOP_LEVEL",
    "ALLIANCE_ATTEND", "ALLIANCE_EXP_REWARD", "ALLIANCE_REQUEST_SUPPORT", "ALLIANCE_SKILL",
    "ALLIANCE_EMBLEM_BG", "ALLIANCE_EMBLEM_SYMBOL", "ALLIANCE_EMBLEM_BORDER", "GAME_CONFIG",
    "DOMINATION", "DOMINATION_APPROACH", "DOMINATION_MOB", "DOMINATION_CONDITION",
    "DOMINATION_TIMER", "DOMINATION_SKILL", "DOMINATION_SPECIAL_PLACE", "DOMINATION_DISPATCH",
    "DOMINATION_RANK_REWARD", "DOMINATION_OCCUPY_REWARD", "DOMINATION_ATTACK_REWARD", "COMMON_REWARD",
}


def local_equal_draw(rows):
    ordered = sorted(rows, key=lambda row: (row["Type"], row["value"], row["qty"], row["highlightCount"], row["jackpot"]))
    if not ordered or any(row["qty"] <= 0 for row in ordered):
        raise ValueError("Alliance draw has invalid candidates")
    weight, remainder = divmod(1_000_000, len(ordered))
    return [dict(outcome(row), weight=weight + (index < remainder)) for index, row in enumerate(ordered)]


def export(bundle, probabilities, output):
    import UnityPy

    tables = {}
    for asset in UnityPy.load(str(bundle)).objects:
        if asset.type.name not in ("MonoBehaviour", "TextAsset") or (name := asset.peek_name()) not in TABLES:
            continue
        if name in tables:
            raise ValueError(f"Duplicate table {name}")
        if asset.type.name == "TextAsset":
            raw = base64.b64decode(asset.read().m_Script, validate=True).decode("utf-16")
            tables[name] = [{key: int(value) for key, value in row.items()}
                            for row in csv.DictReader(raw.splitlines(), delimiter="\t")]
        else:
            node = asset.read_typetree()
            if name in {"GAME_CONFIG", "ALLIANCE_SHOP_LEVEL", "RANDOM_PICK"} or name.startswith("ALLIANCE_EMBLEM_"):
                tables[name] = {key: value for key, value in node.items() if not key.startswith("m_")}
            else:
                tables[name] = node["values"] if "values" in node else node["list"]
    if missing := TABLES - tables.keys():
        raise ValueError(f"Missing tables: {sorted(missing)}")

    attack_groups = {row["rewardGroupId"] for row in tables["DOMINATION_ATTACK_REWARD"]}
    attack_rewards = [row for row in tables["COMMON_REWARD"] if row["GroupId"] in attack_groups]
    if {row["GroupId"] for row in attack_rewards} != attack_groups or any(row["RewardQty"] <= 0 for row in attack_rewards):
        raise ValueError("Domination attack reward groups are incomplete")
    tables["COMMON_REWARD"] = attack_rewards

    stages = {row["stageId"]: row for row in tables.pop("STAGE")}
    battle = tables["ALLIANCE_BATTLE"]
    stage_ids = {row["stageId"] for row in battle}
    if len({(row["battleGroup"], row["chapter"], row["type"]) for row in battle}) != len(battle):
        raise ValueError("Ambiguous alliance battle calendar")
    if any(stage not in stages for stage in stage_ids):
        raise ValueError("Alliance battle stage is missing")
    if any(row["StageId"] not in stage_ids for row in tables["ALLIANCE_BATTLE_SCORE_REWARD"]):
        raise ValueError("Alliance battle score threshold refers to a missing stage")
    stage_groups = {stage // 100: stage for stage in stage_ids}
    if len(stage_groups) != len(stage_ids):
        raise ValueError("Alliance modes share a stage group ambiguously")
    mob_scores = {row["mobId"]: row["allianceScore"] for row in tables.pop("MOB_LIST")}
    stage_mobs = {stage: set() for stage in stage_ids}
    for row in tables.pop("STAGE_INFO"):
        level = row["levelScriptId"]
        if level // 100 in stage_groups and row["infoType"] in (1, 2) and row["infoValue"] in mob_scores:
            stage_mobs[stage_groups[level // 100]].add(row["infoValue"])
    for mob_id in mob_scores:
        # The current scripts have mob substitutions missing from STAGE_INFO,
        # e.g. relay's 532740101. Stage-specific mob IDs carry the script ID.
        level = mob_id % 1_000_000
        if level // 100 in stage_groups:
            stage_mobs[stage_groups[level // 100]].add(mob_id)
    for row in battle:
        stage_mobs[row["stageId"]].update(mob for mob in row["mobIDs"] if mob > 0)
    mobs = {stage: [{"id": mob, "score": mob_scores[mob]} for mob in sorted(ids)]
            for stage, ids in stage_mobs.items()}
    random_pick = tables.pop("RANDOM_PICK")
    with gzip.open(probabilities, "rt", encoding="utf-8") as stream:
        published = json.load(stream)
    if (published["clientVersion"], published["clientBuild"]) != ("12.4.1", 280093):
        raise ValueError("Alliance probability source does not match the active content")
    score_pools = {row["RewardValue"] for row in tables["ALLIANCE_BATTLE_SCORE_REWARD"] if row["RewardType"] == 300}
    attend_pools = {row["rewardValue"] for row in tables["ALLIANCE_ATTEND"] if row["rewardType"] == 300}
    partition = published["partitions"]["4"]["0"]["0"]
    all_pools = score_pools | attend_pools
    known_pools = all_pools & {group["c2"] for group in partition["groups"]}
    draws = published_draws(random_pick, partition, known_pools)
    local_pools = all_pools - known_pools
    local_candidates = multimap(random_pick, local_pools)
    if local_candidates.keys() != local_pools:
        raise ValueError("Alliance local draws differ from the current candidate catalog")
    draws.update((str(pool), local_equal_draw(rows)) for pool, rows in local_candidates.items())
    config = tables.pop("GAME_CONFIG")
    selected = {k: v for k, v in config.items()
                if "ALLIANCE" in k.upper() or k.startswith(("DOMINATION", "INFINITY_CHALLENGE"))}
    doc = {"schemaVersion": 1, "sourceVersion": "12.4.1", "sourceBuild": 280093,
           "bundleSha256": hashlib.sha256(bundle.read_bytes()).hexdigest(),
           "config": selected, "tables": tables, "stageMobs": mobs, "draws": draws,
           "localEqualDraws": sorted(local_pools),
           "probabilitySha256": hashlib.sha256(probabilities.read_bytes()).hexdigest()}
    payload = (json.dumps(doc, ensure_ascii=False, separators=(",", ":"), sort_keys=True) + "\n").encode("utf-8")
    output.write_bytes(gzip.compress(payload, mtime=0))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundle", type=Path)
    parser.add_argument("probabilities", type=Path)
    parser.add_argument("output", type=Path)
    arguments = parser.parse_args()
    export(arguments.bundle, arguments.probabilities, arguments.output)
