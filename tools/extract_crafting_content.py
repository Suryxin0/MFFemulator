"""Combine the target converter tables, ExchangeInfo odds, and published item pools."""
import argparse
import gzip
import hashlib
import json
from collections import defaultdict
from pathlib import Path

from extract_artifact_content import keyed, multimap, unique
from extract_sword_content import read_tables


TABLES = {"GAME_CONFIG", "EXCHANGE_ITEM", "EXCHANGE_CATEGORY", "EXCHANGE_MATERIAL",
          "EXCHANGE_MATERIAL_EQUIPLIST", "EXCHANGE_LEVEL", "RANDOM_PICK", "HERO_LIST"}


def build(tables, catalog, exchange, digest):
    if catalog["probVersion"] != exchange["probVersion"]:
        raise ValueError("converter odds and published pools use different revisions")
    categories = {row["categoryId"] for row in tables["EXCHANGE_CATEGORY"]["list"] if row["apply"] == 1}
    recipes = unique((r for r in tables["EXCHANGE_ITEM"]["list"] if r["apply"] == 1),
                     lambda r: r["exchangeId"], "crafting recipe")
    odds = unique(exchange["exchangeProb"], lambda r: r["exchangeID"], "crafting odds")
    if odds.keys() != recipes.keys() or {r["categoryId"] for r in recipes.values()} != categories:
        raise ValueError("converter static and dynamic recipe coverage differs")
    materials = defaultdict(lambda: defaultdict(list))
    equipment = {key: [row["equipValue"] for row in value]
                 for key, value in multimap(tables["EXCHANGE_MATERIAL_EQUIPLIST"]).items()}
    for row in tables["EXCHANGE_MATERIAL"]["list"]:
        kind, value = row["materialType"], row["materialValue"]
        if kind not in (100, 9999) or kind == 9999 and value not in equipment:
            raise ValueError("unknown crafting material type or equipment group")
        materials[row["exchangeId"]][row["materialGroupId"]].append(
            dict(slot=row["slot"], itemIds=equipment[value] if kind == 9999 else [value],
                 quantity=row["materialQty"], needsSelection=kind == 9999))
    if materials.keys() != recipes.keys():
        raise ValueError("converter material coverage differs from recipes")

    pools = defaultdict(list)
    for row in catalog["partitions"]["3"]["0"]["0"]["rows"]:
        if (row["cType"], row["c1"], row["type"], row["min"]) != (3, 11, 2, row["max"]):
            raise ValueError("unrecognized published crafting pool entry")
        pools[row["c2"]].append(dict(itemId=int(row["value"]), quantity=row["min"], weight=row["prob"]))
    if any(sum(r["weight"] for r in pool) != 1_000_000 for pool in pools.values()):
        raise ValueError("published crafting pool weights do not sum to one")
    for key, row in recipes.items():
        for field in ("reward", "jackpotReward"):
            kind = row[field + "Type"]
            if kind not in (0, 100, 300, 307) or kind == 300 and row[field + "Value"] not in pools:
                raise ValueError(f"incomplete reward data for crafting recipe {key}")
        jackpot, success = odds[key]["jackpotProb"], odds[key]["succProb"]
        if min(jackpot, success) < 0 or jackpot + success > 10_000 or bool(jackpot) != bool(row["jackpotRewardType"]):
            raise ValueError(f"invalid odds for crafting recipe {key}")
        row.update(jackpotProb=jackpot, succProb=success, materials=materials[key])

    levels = keyed(tables["EXCHANGE_LEVEL"])
    if set(levels) != set(range(1, len(levels) + 1)) or exchange["machineLV"] not in levels:
        raise ValueError("converter upgrade schedule is incomplete")
    for level in levels.values():
        level["materials"] = [dict(itemId=level[f"reqItemId{i}"], quantity=level[f"reqItemQty{i}"])
                              for i in range(1, 4) if level[f"reqItemId{i}"] != 0]
    selector_ids = {r["rewardValue"] for r in recipes.values() if r["rewardType"] == 307}
    hero_rows = keyed(tables["HERO_LIST"])
    hero_choices = {}
    for pool, candidates in multimap(tables["RANDOM_PICK"], selector_ids).items():
        choices = [hero_rows[r["value"]] for r in candidates if r["Type"] == 200]
        if any(x["tier"] != 2 or x["grade"] != 6 or x["heroMapId"] <= 0 or x["heroMapRefundCount"] <= 0 for x in choices):
            raise ValueError("unrecognized converter hero selector choice")
        if choices:
            hero_choices[pool] = {x["heroId"]: dict(fragment=x["heroMapId"], refund=x["heroMapRefundCount"])
                                  for x in choices}
    canonical_odds = json.dumps(odds, sort_keys=True, separators=(",", ":")).encode("utf-8")
    config = tables["GAME_CONFIG"]
    return dict(sourceVersion=catalog["clientVersion"], bundleSha256=digest, probabilityRevision=catalog["probVersion"],
                exchangeOddsSha256=hashlib.sha256(canonical_odds).hexdigest(), machineId=exchange["machineID"],
                unlockStage=config["UnlockShieldLabStageId"], eventCategory=config["EXCHANGE_EVENT_CATEGORY"],
                levels=levels, recipes=recipes, pools=pools, heroChoices=hero_choices)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--probabilities", type=Path, required=True)
    parser.add_argument("--exchange-capture", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    raw = json.loads(args.exchange_capture.read_text(encoding="utf-8"))["response"]["plaintext"]
    desc = (json.loads(raw) if isinstance(raw, str) else raw)["desc"]
    with gzip.open(args.probabilities, "rt", encoding="utf-8") as stream:
        catalog = json.load(stream)
    data = build(read_tables(args.bundle, TABLES), catalog, desc, hashlib.sha256(args.bundle.read_bytes()).hexdigest())
    body = (json.dumps(data, sort_keys=True, separators=(",", ":"), allow_nan=False) + "\n").encode("utf-8")
    args.output.write_bytes(body)
    print(f"{len(data['recipes'])} recipes, {len(data['pools'])} pools, SHA-256 {hashlib.sha256(body).hexdigest()}")


if __name__ == "__main__":
    main()
