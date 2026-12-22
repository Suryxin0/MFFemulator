"""Extract pass definitions and observed 12.4.1 server windows."""

import argparse
import gzip
import hashlib
import json
from collections import defaultdict
from pathlib import Path

from extract_sword_content import read_tables
from extract_uniform_shop import FIELDS, read_snapshot


def rows(table):
    return table.get("values", table.get("list", []))


def response(path):
    row = json.loads(path.read_text(encoding="utf-8-sig"))
    return json.loads(row["response"]["plaintext"])


def extract(bundle, archive, login, sync, client):
    names = {
        "FUTURE_PASS", "FUTURE_PASS_STEP", "FUTURE_PASS_CONTENTS", "FUTURE_PASS_REWARD", "WEEKLY_PASS",
        "WEEKLY_PASS_REWARD", "COMMON_REWARD", "ACHIEVEMENTS", "GAME_CONFIG", "ACTION_ABILITY", "ITEM_PACKAGE",
    }
    tables = read_tables(bundle, names)
    future = response(login)["desc"]["futurePassInfo"]
    sync_reply = response(sync)
    weekly = sync_reply["desc"]["userWeeklyPassInfo"]
    future_rows = [row for row in rows(tables["FUTURE_PASS"]) if row["passId"] == future["futurePassSeason"]]
    future_metadata = {(row["rewardGroupId"], row["goodsId1_unused"], row["goodsId2_unused"]) for row in future_rows}
    (reward_group, legendary_goods, mythic_goods), = future_metadata
    weekly_definitions = {row["PassId"]: row for row in rows(tables["WEEKLY_PASS"])}
    weekly_row = weekly_definitions[weekly["passID"]]
    assert future["startTime"] < future["endTime"] and sync_reply["now"] < weekly["passEndTime"]

    def reward(kind, value, count, highlight=0):
        return {"type": kind, "value": value, "quantity": count, "highlight": highlight}

    shop, revision, shop_hash = read_snapshot(archive, client)
    shop_by_id = {row[1]: row for row in shop}
    abilities = {row["groupId"]: row["abilityId"] for row in rows(tables["ACTION_ABILITY"])}
    packages = {row["id"]: row["list"] for row in rows(tables["ITEM_PACKAGE"])}
    goods = []
    for goods_id in (legendary_goods, mythic_goods, weekly_row["GoodsId"]):
        row = shop_by_id[goods_id]
        kind, value = row[27], row[28]
        if kind == 502:
            group = value
        elif kind == 512:
            item, = packages[value]
            assert item["Type"] == 500 and item["qty"] == 1
            group = item["value"]
            assert abilities[group] == weekly_row["PremiumAbility"]
        else:
            raise ValueError(f"unsupported pass product type {kind}")
        assert row[4] == 6 and row[29] == 1
        wire = {(FIELDS | {46: "webLink"})[field]: raw.decode() if isinstance(raw, bytes) else raw
                for field, raw in row.items() if field != 10}
        goods.append({"id": goods_id, "ability": abilities[group], "row": wire})

    common = defaultdict(list)
    for row in rows(tables["COMMON_REWARD"]):
        common[row["GroupId"]].append(reward(row["RewardType"], row["RewardValue"], row["RewardQty"], row["Highlight"]))

    weekly_rewards = []
    weekly_missions = []
    for pass_id, pass_def in sorted(weekly_definitions.items()):
        for row in rows(tables["WEEKLY_PASS_REWARD"]):
            if row["PassRewardGroupId"] != pass_def["PassRewardGroupId"]:
                continue
            weekly_rewards.append({"passId": pass_id, "step": row["Step"], "points": row["Point"],
                                   "free": common[row["FreeRewardGroupId"]], "premium": common[row["PremiumRewardGroupId"]]})
        for row in rows(tables["ACHIEVEMENTS"]):
            if not row["apply"] or row["groupId"] != pass_def["AchieveGroupId"]:
                continue
            weekly_missions.append({
                "passId": pass_id, "id": row["id"], "activity": row["acheieveType"], "goal": row["complete"],
                "value1": row["value1"], "value2": row["value2"], "passPoints": row["passPoint"],
            })

    return {
        "schemaVersion": 1, "sourceVersion": client, "bundleSha256": hashlib.sha256(bundle.read_bytes()).hexdigest(),
        "loginSha256": hashlib.sha256(login.read_bytes()).hexdigest(), "syncSha256": hashlib.sha256(sync.read_bytes()).hexdigest(),
        "sourceShopVersion": revision, "sourceShopSha256": shop_hash,
        "futureUnlockStage": tables["GAME_CONFIG"]["FUTURE_PASS_UNLOCK"],
        "weeklyUnlockStage": tables["GAME_CONFIG"]["PASS_CONTETNS_UNLOCK"],
        "weeklyUnlockLevel": tables["GAME_CONFIG"]["WEEKLY_PASS_UNLOCK_LEVEL"],
        "seasons": [{"id": future["futurePassSeason"], "starts": future["startTime"], "ends": future["endTime"],
                     "legendaryGoods": legendary_goods, "mythicGoods": mythic_goods, "rewardGroup": reward_group}],
        "weeklyWindows": [{"id": weekly["passID"], "starts": sync_reply["now"], "ends": weekly["passEndTime"],
                           "wholeEnds": weekly["weeklyPassEndTime"], "premiumGoods": weekly_row["GoodsId"]}],
        "futureSteps": [{"id": row["step"], "points": row["passPoint"], "price": row["buyCash"]}
                        for row in rows(tables["FUTURE_PASS_STEP"])],
        "futureActivities": [{"id": row["index"], "stageType": row["stageType"],
                              "points": [row["passPoint"], row["passPoint2"], row["passPoint3"]]}
                             for row in rows(tables["FUTURE_PASS_CONTENTS"])],
        "futureRewards": [{"group": row["rewardGroupId"], "id": row["rewardId"], "step": row["step"], "grade": row["grade"],
                           "reward": reward(row["rewardType"], row["rewardValue"], row["rewardQty"], row["highlight"])}
                          for row in rows(tables["FUTURE_PASS_REWARD"]) if row["rewardType"] > 0 and row["rewardQty"] > 0],
        "weeklyRewards": weekly_rewards, "weeklyMissions": weekly_missions, "goods": goods,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for flag in ("bundle", "archive", "login", "sync", "output"):
        parser.add_argument(f"--{flag}", type=Path, required=True)
    parser.add_argument("--client", required=True)
    args = parser.parse_args()
    data = extract(args.bundle, args.archive, args.login, args.sync, args.client)
    body = json.dumps(data, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    args.output.write_bytes(gzip.compress(body + b"\n", mtime=0))


if __name__ == "__main__":
    main()
