"""Extract 12.4.1 point-shop rules and the item-package definitions they use."""
import argparse
import base64
import csv
import gzip
import hashlib
import json
from collections import defaultdict
from pathlib import Path
from urllib.parse import unquote

import UnityPy

from extract_artifact_content import keyed, multimap, unique
from extract_shop_content import match_odds, outcome
from extract_sword_content import read_tables
from extract_uniform_shop import FIELDS, decode_cache, read_preferences, read_snapshot


def localized_goods(path, ids):
    wanted = {f"GOODS_{i}": i for i in ids}
    names = {}
    for obj in UnityPy.load(str(path)).objects:
        if obj.type.name != "MonoBehaviour":
            continue
        table = obj.read_typetree()
        if "keyTable" not in table:
            continue
        values = table["valueTable"]
        localized = dict(zip(values["keys"], values["values"], strict=True))
        keys = table["keyTable"]
        for name, reference in zip(keys["keys"], keys["values"], strict=True):
            if name in wanted and reference in localized:
                names[wanted[name]] = localized[reference].strip()
    return names


def reward(kind, value, quantity):
    return dict(type=kind, value=value, quantity=quantity)


def vip_thresholds(bundle):
    assets = [obj.read() for obj in UnityPy.load(str(bundle)).objects if obj.type.name == "TextAsset"]
    asset, = (entry for entry in assets if entry.m_Name == "VIP")
    table = base64.b64decode(asset.m_Script).decode("utf-16-le")
    rows = sorted((int(row["ID"]), int(row["REQ_CASH_AMT"]))
                  for row in csv.DictReader(table.splitlines(), delimiter="\t"))
    if [level for level, _ in rows] != list(range(1, len(rows) + 1)):
        raise ValueError("VIP levels are incomplete")
    return [amount for _, amount in rows]


def build(rows, names, tables, odds, bonuses, conditional, version, digest, client_version, input_hashes, vip,
          renewals=None):
    goods = unique((r for r in rows if r[4] == 6), lambda r: r[1], "cash product")
    packs = keyed(tables["ITEM_PACKAGE"])
    abilities = keyed(tables["ACTION_ABILITY"])
    renewal_by_goods = {row["goodsId"]: row for row in (renewals or [])}
    term_groups = {
        11089: 4,   # Daily bonus crystals.
        11090: 307, # Daily biometric selection.
        11091: 307, # Daily X-gene selection.
        11092: 28,  # Daily boost points.
    }
    quest_table = tables["EPIC_QUEST_SET"]
    entitlements = {row["deluxeAbility"]: (1, row["epicQuestGroup"])
                    for row in quest_table.get("values", quest_table.get("list", [])) if row["deluxeAbility"]}
    entitlements.update((row["abilityId"], (3, row["storyId"])) for row in tables["DYNAMIC_STORY"]["values"])
    war_abilities = {}
    for row in rows:
        if row[4] not in (1, 6) or row[27] not in (100, 103) or row[29] != 1 or row[28] not in packs:
            continue
        unlocks = [abilities[entry["value"]]["abilityId"] for entry in packs[row[28]]["list"]
                   if entry["Type"] == 500 and entry["value"] in abilities]
        if len(unlocks) == 1 and unlocks[0] in entitlements:
            war_abilities[row[1]] = unlocks[0]
    standard_war = unique((row for row in rows if row[1] in war_abilities and row[4] == 1),
                          lambda row: row[1], "standard War product")
    standard_ids = {war_abilities[row[1]]: row[1] for row in unique(standard_war.values(),
                    lambda row: war_abilities[row[1]], "standard War entitlement").values()}
    by_goods = defaultdict(list)
    for row in bonuses:
        if row[1] in goods:
            by_goods[row[1]].append(dict(starts=row[5], ends=row[6], reward=reward(row[3], row[4], row[2])))

    offers = []
    war_deluxe = 194214
    war_chest = 92030001
    for key, row in sorted((goods | standard_war).items()):
        crystals = row[2] == 5 and row[27] == 4 and row[28] == 0 and row[29] > 0
        war = None
        term = None
        if row[2] == 15 and row[27] == 103 and row[29] == 1 and row[13] in abilities and key in renewal_by_goods:
            ability = abilities[row[13]]
            effect = ability["abilityId"]
            renewal = renewal_by_goods[key]
            if effect in term_groups and any(attachment["Type"] == 500 and attachment["value"] == row[13] and
                    attachment["qty"] == 1 for attachment in packs[row[28]]["list"]):
                kind = term_groups[effect]
                value = int(ability["_param0"]["value"])
                daily = reward(kind, value, 1) if kind == 307 else reward(kind, 0, value)
                choices = [outcome(attachment) for attachment in multimap(tables["RANDOM_PICK"], {value}).get(value, [])] \
                    if kind == 307 else []
                term = dict(group=row[13], ability=effect, duration=round(ability["time"]), value=value,
                            daily=daily, choices=choices, renewBefore=renewal["termBonusTimePre"],
                            renewAfter=renewal["termBonusTime"], renewalReward=reward(
                                renewal["rewardType"], renewal["rewardValue"], renewal["rewardQty"]))
        vip_gain = row[29] if crystals else 0
        if key in war_abilities:
            ability = war_abilities[key]
            kind, group = entitlements[ability]
            war = dict(kind=kind, ability=ability, group=group, standardGoods=standard_ids[ability])
            if key == war_deluxe:
                vip_gain = 2500  # 12.4.1 special deluxe details and user-supplied official screenshot.
        elif key == war_chest:
            war = dict(kind=2, ability=0, group=0)
        # New agent, subscription, event pass, relay and account-conditioned
        # offers are recovered inventory metadata for a later policy pass.
        if (war is None and term is None and (not (crystals or row[2] in (9, 23, 24)) or not row[18] or not names.get(key) or key in conditional
                or any(row.get(i, 0) for i in (11, 13, 14, 15, 17, 21, 35, 40, 46)))):
            continue
        wire = {field: row[i].decode("utf-8") if isinstance(row[i], bytes) else row[i]
                for i, field in (FIELDS | {46: "webLink"}).items() if i in row and i != 10}
        offers.append(dict(id=key, name=names.get(key, ""), price=row[6], starts=row[22], ends=row[23], clientRow=wire,
                           dailyLimit=row[9], limit=row[20], resetType=row[43], resetValue=row[44],
                           mileage=row.get(42, 0), vipGain=vip_gain, **({"war": war} if war is not None else {}),
                           **({"subscription": term} if term is not None else {}),
                           primary=reward(103 if key in standard_war else row[27], row[28], row[29]),
                           bonus=([reward(row[24], row[25], row[26])] if row[24] else []),
                           timed=by_goods[key]))

    groups = defaultdict(list)
    for partition in (odds["partitions"]["4"]["0"]["0"], odds["partitions"]["3"]["0"]["0"]):
        for group in partition["groups"]:
            start = group["start"]
            groups[group["c2"]].append(partition["rows"][start:start + group["count"]])
    static = multimap(tables["RANDOM_PICK"], groups.keys())
    weighted = {pool: candidates for pool in sorted(static.keys())
                if (candidates := match_odds(static[pool], groups[pool]))}

    mileage = [row for row in tables["MILEAGE"]["list"] if row["groupType"] == 1 and row["gradeQty"] > 0]
    # 12.4.1 shop event 7908 selects FIRST_PURCHASE row 3.
    first = unique(tables["FIRST_PURCHASE"]["list"], lambda row: row["id"], "first purchase")[3]
    if first["itemType"] != 307 or first["minMileage"] != 0:
        raise ValueError("Unsupported first purchase reward")
    selectors = {r["_rewardValue"] for r in mileage if r["_rewardType"] == 307} | {first["itemID"]}
    random = {r["_rewardValue"] for r in mileage if r["_rewardType"] == 300}
    heroes = keyed(tables["HERO_LIST"])
    hero_choices = {}
    hero_draws = {}
    for key in sorted(war_abilities):
        package = (goods | standard_war)[key][28]
        hero, = (row["value"] for row in packs[package]["list"] if row["Type"] == 200)
        form = heroes[hero]
        if form["grade"] not in (1, 6) or form["tier"] != 1 or form["heroMapRefundCount"] <= 0:
            raise ValueError("Unexpected War package hero baseline")
        hero_choices[package] = {hero: dict(fragment=form["heroMapId"], refund=form["heroMapRefundCount"])}
    for pool, pool_rows in multimap(tables["RANDOM_PICK"], selectors | random).items():
        if not all(r["Type"] == 200 and r["qty"] == 1 for r in pool_rows):
            continue
        expected_tier = 1 if pool in random else 3 if pool == first["itemID"] else 2
        candidates = [heroes[r["value"]] for r in pool_rows]
        if len({r["heroId"] for r in candidates}) != len(candidates) or not all(
                r["tier"] == expected_tier and r["grade"] == 6 and r["heroMapId"] > 0
                and r["heroMapRefundCount"] > 0 for r in candidates):
            continue
        if pool in random:
            draw = match_odds(pool_rows, groups[pool], reward_types=(200,), published_type=5)
            if not draw:
                continue
            hero_draws[pool] = draw
        hero_choices[pool] = {r["heroId"]: dict(fragment=r["heroMapId"], refund=r["heroMapRefundCount"]) for r in candidates}
    if first["itemID"] not in hero_choices:
        raise ValueError("First purchase selector has no supported candidates")
    point_pools = {row["primary"]["value"] for row in offers if row["primary"]["type"] == 307}
    point_selectors = {
        pool: [outcome(row) for row in choices]
        for pool, choices in multimap(tables["RANDOM_PICK"], point_pools).items()
        if all(row["Type"] == 100 for row in choices)
    }

    return dict(sourceVersion=client_version, sourceShopVersion=version, sourceSha256=digest,
                **input_hashes, billingCount=len(goods), probabilityRevision=odds["probVersion"],
                offers=offers, draws=weighted, vipThresholds=vip, shopHeroChoices=hero_choices, heroMailDraws=hero_draws,
                firstPurchaseSelector=first["itemID"], pointSelectors=point_selectors,
                mileageTiers=[dict(group=row["groupValue"], grade=row["grade"], points=row["gradeQty"],
                                   reward=reward(row["_rewardType"], row["_rewardValue"], row["_rewardQty"]))
                              for row in mileage],
                packages={key: [reward(r["Type"], r["value"], r["qty"])
                                for r in sorted(row["list"], key=lambda r: r["order"])]
                          for key, row in sorted(packs.items())})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("archive", "bundle", "localization", "probabilities", "output"):
        parser.add_argument(f"--{name}", type=Path, required=True)
    args = parser.parse_args()
    with gzip.open(args.probabilities, "rt", encoding="utf-8") as stream:
        odds = json.load(stream)
    rows, version, digest = read_snapshot(args.archive, odds["clientVersion"])
    prefs = read_preferences(args.archive, {"SHOP_EXTRA_BONUS_DATA", "RELAY_SHOP_DATA", "SHOP_CONDITION_LIST",
                                            "TERM_GOODS_REBUY_BONUS"})
    bonuses, bonus_digest = decode_cache(prefs["SHOP_EXTRA_BONUS_DATA"])
    relays, relay_digest = decode_cache(prefs["RELAY_SHOP_DATA"])
    conditions, condition_digest = decode_cache(prefs["SHOP_CONDITION_LIST"])
    conditional = {r[1] for r in relays} | {r[2] for r in conditions}
    renewals = unquote(prefs["TERM_GOODS_REBUY_BONUS"])
    hashes = dict(bundleSha256=hashlib.sha256(args.bundle.read_bytes()).hexdigest(),
                  localizationSha256=hashlib.sha256(args.localization.read_bytes()).hexdigest(),
                  bonusSha256=bonus_digest, relaySha256=relay_digest, conditionSha256=condition_digest,
                  termRebuySha256=hashlib.sha256(renewals.encode()).hexdigest())
    result = build(rows, localized_goods(args.localization, {r[1] for r in rows if r[4] == 6}),
                   read_tables(args.bundle, {"ITEM_PACKAGE", "RANDOM_PICK", "MILEAGE", "HERO_LIST", "FIRST_PURCHASE",
                                             "ACTION_ABILITY", "EPIC_QUEST_SET", "DYNAMIC_STORY"}), odds, bonuses, conditional,
                   version, digest, odds["clientVersion"], hashes, vip_thresholds(args.bundle), json.loads(renewals))
    data = gzip.compress((json.dumps(result, sort_keys=True, ensure_ascii=False, separators=(",", ":"),
                                     allow_nan=False) + "\n").encode(), mtime=0)
    args.output.write_bytes(data)
    print(f"{len(result['offers'])} point-shop source rows, {len(result['packages'])} packages, "
          f"{len(result['draws'])} verified pools, SHA-256 {hashlib.sha256(data).hexdigest()}")


if __name__ == "__main__":
    main()
