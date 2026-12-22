"""Export Timeline Battle's native key defaults and ranked league definitions."""

import argparse
import base64
import csv
import hashlib
import json
from pathlib import Path

import UnityPy

from extract_artifact_content import multimap
from extract_sword_content import read_tables


def export(bundle: Path, output: Path, version: str) -> None:
    tables = read_tables(bundle, {"GAME_CONFIG", "CARD_CONTENTS", "ARENA_RANK_REWARD"})
    card_group, = (group for group, entries in multimap(tables["CARD_CONTENTS"]).items()
                   if any(entry["stageType"] == 5 for entry in entries))
    assets = [obj.read() for obj in UnityPy.load(str(bundle)).objects if obj.type.name == "TextAsset"]
    league_source, = (item for item in assets if item.m_Name == "ARENA_LEAGUE")
    text = base64.b64decode(league_source.m_Script).decode("utf-16-le")
    rows = list(csv.DictReader(text.splitlines(), delimiter="\t"))
    leagues = [{"id": int(row["LEAGUE_ID"]), "promotionType": int(row["PROMOTION_TYPE"]),
                "promotion": int(row["PROMOTION"]), "promotionLeague": int(row["PROMOTION_LEAGUE_ID"]),
                "demotionType": int(row["DEMOTION_TYPE"]), "demotion": int(row["DEMOTION"]),
                "demotionLeague": int(row["DEMOTION_LEAGUE_ID"]), "size": int(row["PLAYER_MAX"])}
               for row in rows]
    rank_rewards = [
        {"league": league, "rankType": row["rank_type"], "minimum": row["min"], "maximum": row["max"],
         "rewards": [{"type": row["type" + suffix], "value": row["value" + suffix], "quantity": row["qty" + suffix]}
                     for suffix in ("", "2") if row["type" + suffix] and row["qty" + suffix] > 0]}
        for league, entries in sorted(multimap(tables["ARENA_RANK_REWARD"]).items())
        for row in entries if row["rank_type"] in (1, 2)
    ]
    output.write_text(json.dumps({
        "schemaVersion": 2,
        "sourceVersion": version,
        "bundleSha256": hashlib.sha256(bundle.read_bytes()).hexdigest(),
        "startingKeys": tables["GAME_CONFIG"]["DEFAULT_ARENA_KEY"],
        "cardGroup": card_group,
        "buffPointItem": tables["GAME_CONFIG"]["ARENA_BUFF_POINT_ID"],
        "challengerPreviewSize": tables["GAME_CONFIG"]["ARENA_CHALLENGER_ADVERTISE_MAX"],
        "leagues": leagues,
        "rankRewards": rank_rewards,
    }, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundle", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--client", required=True)
    args = parser.parse_args()
    export(args.bundle, args.output, args.client)
