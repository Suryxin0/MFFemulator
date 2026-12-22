"""Export the current Team Battle Arena stage, currency, and rematch table."""

import argparse
import hashlib
import json
from pathlib import Path

from extract_artifact_content import multimap


def extract(bundle, target, version):
    import UnityPy

    names = {"GAME_CONFIG", "STAGE", "CARD_CONTENTS", "COMMON_REWARD", "TEAM_BATTLE_ARENA_PRICE",
             "TEAM_BATTLE_ARENA_LEAGUE", "TEAM_BATTLE_ARENA_RANK_REWARD"}
    tables = {obj.peek_name(): obj.read_typetree() for obj in UnityPy.load(str(bundle)).objects
              if obj.type.name == "MonoBehaviour" and obj.peek_name() in names}
    config_table = tables["GAME_CONFIG"]
    config = config_table.get("values", config_table.get("list", config_table))
    stage = config["TEAM_BATTLE_ARENA_STAGE_ID"]
    stage_row, = (row for row in tables["STAGE"]["values"] if row["stageId"] == stage)
    if stage_row["enableAutoStage"] != 1 or stage_row["clearTicketConsumption"] <= 0:
        raise ValueError("Team Battle Arena auto-run rules are missing")
    stage_type = stage_row["stageType"]
    card_group, = (key for key, rows in multimap(tables["CARD_CONTENTS"]).items()
                   if any(row["stageType"] == stage_type for row in rows))
    prices = sorted(tables["TEAM_BATTLE_ARENA_PRICE"]["list"], key=lambda row: row["resetTime"])
    if [row["resetTime"] for row in prices] != list(range(1, len(prices) + 1)):
        raise ValueError("Team Battle Arena rematch prices are not sequential")
    rank_rows = tables["TEAM_BATTLE_ARENA_RANK_REWARD"]["values"]
    common_rewards = multimap(tables["COMMON_REWARD"], {row["rewardGroupId"] for row in rank_rows})
    value = {
        "schemaVersion": 1,
        "sourceVersion": version,
        "bundleSha256": hashlib.sha256(bundle.read_bytes()).hexdigest(),
        "stage": stage,
        "autoClearTickets": stage_row["clearTicketConsumption"],
        "cardGroup": card_group,
        "initialScore": config["TEAM_BATTLE_ARENA_DEFAULT_POINT"],
        "initialLeague": min(row["leagueId"] for row in tables["TEAM_BATTLE_ARENA_LEAGUE"]["list"]),
        "matchCount": config["TEAM_BATTLE_ARENA_MATCH_USER_COUNT"],
        "rewardedPlays": config["TEAM_BATTLE_ARENA_DEFAULT_KEY"],
        "tokenItem": config["TEAM_BATTLE_ARENA_TOKEN_ITEM_ID"],
        "rematchPrices": [row["price"] for row in prices],
        "rankRewards": [{"leagueId": row["leagueId"], "rankType": row["rankType"], "rankMin": row["rankMin"],
                         "rankMax": row["rankMax"], "groupId": row["rewardGroupId"],
                         "rewards": [{"type": reward["RewardType"], "value": reward["RewardValue"],
                                      "quantity": reward["RewardQty"]} for reward in common_rewards[row["rewardGroupId"]]]}
                        for row in rank_rows],
    }
    target.write_bytes((json.dumps(value, indent=2) + "\n").encode("utf-8"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--client", required=True)
    args = parser.parse_args()
    extract(args.bundle, args.output, args.client)
