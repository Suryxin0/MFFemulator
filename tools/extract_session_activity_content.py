"""Export attendance and daily quiz rules from the target client bundle."""

import argparse
import gzip
import hashlib
import json
from pathlib import Path

from extract_artifact_content import keyed


def reward(kind, value, quantity):
    return {"type": kind, "value": value, "quantity": quantity}


def attendance_mail_draws(groups, item_table, public_odds, client):
    items = keyed(item_table)
    inventory_pools = {row["useValue"] for row in items.values() if row["itemType"] == 300}
    pools = {row["value"] for group in groups.values() for row in group.values() if row["type"] == 300}
    with gzip.open(public_odds, "rt", encoding="utf-8") as source:
        published = json.load(source)
    partition = published["partitions"]["4"]["0"]["0"]
    if (published["schema_version"] != 1 or published["clientVersion"] != client or
            partition["probVersion"] != published["probVersion"] or partition["categoryType"] != 4):
        raise ValueError("attendance mail probability partition does not match the client version")
    draws = {}
    for pool in sorted(pools - inventory_pools):
        entries = [group for group in partition["groups"] if group["c2"] == pool]
        if len(entries) != 1 or entries[0]["count"] != 1 or entries[0]["probSum"] != 1_000_000:
            raise ValueError(f"ambiguous attendance mail pool {pool}")
        group = entries[0]
        row = partition["rows"][group["start"]]
        item = int(row["value"])
        if ((row["cType"], row["c1"], row["c2"], row["type"], row["format"], row["prob"]) !=
                (4, group["c1"], pool, 2, 3, 1_000_000) or item not in items or
                row["min"] != row["max"] or row["min"] <= 0):
            raise ValueError(f"invalid deterministic attendance mail pool {pool}")
        draws[pool] = reward(100, item, row["min"])
    return draws


def export(bundle, client, public_odds):
    import UnityPy

    names = {"ATTEND_REWARD", "MARVEL_QUIZ", "GAME_CONFIG", "ITEM"}
    tables = {asset.peek_name(): asset.read_typetree()
              for asset in UnityPy.load(str(bundle)).objects
              if asset.type.name == "MonoBehaviour" and asset.peek_name() in names}
    attendance = tables["ATTEND_REWARD"]
    rows = attendance.get("values", attendance.get("list"))
    # Group 100 is the recurring calendar. Groups 8 and 9 have the manual
    # reward protocol. Their activation/count comes from account state.
    supported_groups = {8, 9, 100}
    groups = {group: {} for group in sorted(supported_groups)}
    for row in rows:
        group = row["attendGroupId"]
        if group not in groups:
            continue
        count = row["count"]
        if count in groups[group] or row["price"] or row["heroId"] or row["attendType"]:
            raise ValueError(f"ambiguous attendance reward {group}/{count}")
        groups[group][count] = reward(row["rewardType"], row["rewardValue"], row["rewardCount"])
    quiz = {}
    for row in tables["MARVEL_QUIZ"]["values"]:
        question = row["quizId"]
        base = row["baseReward"]
        if question in quiz or base["Type"] != 999 or base["value"] != 0 or base["qty"] != row["shieldExp"]:
            raise ValueError(f"ambiguous quiz reward {question}")
        result = {"options": row["sampleCount"], "answer": row["answer"], "shieldExperience": row["shieldExp"]}
        for key, field in (("correct", "successReward"), ("incorrect", "failReward")):
            item = row[field]
            result[key] = reward(item["Type"], item["value"], item["qty"])
        quiz[question] = result
    return {"schemaVersion": 1, "sourceVersion": client, "bundleSha256": hashlib.sha256(bundle.read_bytes()).hexdigest(),
            "probabilitySha256": hashlib.sha256(public_odds.read_bytes()).hexdigest(),
            "monthlyGroup": 100, "attendance": groups,
            "attendanceOnlyDraws": attendance_mail_draws(groups, tables["ITEM"], public_odds, client),
            "quizUnlockStage": tables["GAME_CONFIG"]["UNLOCK_DAILY_QUIZ"],
            "quiz": quiz}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--client", required=True)
    parser.add_argument("--public-odds", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    content = export(args.bundle, args.client, args.public_odds)
    args.output.write_bytes((json.dumps(content, sort_keys=True, separators=(",", ":")) + "\n").encode("utf-8"))


if __name__ == "__main__":
    main()
