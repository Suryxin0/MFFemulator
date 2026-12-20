"""Extract 12.4.1 non-billing goods and verify draw outcomes against the public odds."""
import argparse
import base64
import csv
import gzip
import hashlib
import json
from pathlib import Path

from extract_artifact_content import keyed, multimap, unique
from extract_uniform_shop import FIELDS, decode_cache, read_preferences, read_snapshot


def outcome(row):
    return dict(type=row["Type"], value=row["value"], quantity=row["qty"],
                highlight=row["highlightCount"], jackpot=row["jackpot"])


def match_odds(candidates, published, *, reward_types=(3, 100), published_type=2, gold_value=None):
    # Public type 2 describes an item or resource. The static candidate
    # provides the actual reward type, quantity, highlight and jackpot fields.
    if not candidates or any(r["Type"] not in reward_types for r in candidates):
        return []
    static = {(gold_value if gold_value is not None and r["Type"] == 3 and r["value"] == 0
               else r["value"], r["qty"]): r for r in candidates}
    if len(static) != len(candidates):
        return []
    matches = []
    for group in published:
        if (len(group) != len(static) or sum(r["prob"] for r in group) != 1_000_000
                or any(r["type"] != published_type or r["min"] != r["max"] or r["prob"] < 0 for r in group)
                or {(int(r["value"]), r["min"]) for r in group} != static.keys()):
            continue
        matches.append([dict(outcome(static[int(r["value"]), r["min"]]), weight=r["prob"])
                        for r in group])
    return matches[0] if len(matches) == 1 else []


def read_sources(bundle):
    import UnityPy

    tables = {}
    for obj in UnityPy.load(str(bundle)).objects:
        if obj.type.name == "MonoBehaviour":
            row = obj.read_typetree()
            name = row["m_Name"]
            if name == "RANDOM_PICK":
                tables[name] = row
            elif name == "ITEM":
                tables[name] = keyed(row)
            elif name == "EMBLEM_LIST":
                tables[name] = set(unique(row["list"], lambda r: r["emblemId"], "emblem"))
            elif name == "ACTION_ABILITY":
                tables[name] = unique((r for r in row["values"] if r["abilityId"] == 12026),
                                      lambda r: r["groupId"], "farming price ability")
        elif obj.type.name == "TextAsset":
            row = obj.read()
            if row.m_Name == "VIP":
                tables["VIP"] = list(csv.DictReader(
                    base64.b64decode(row.m_Script).decode("utf-16-le").splitlines(), delimiter="\t"))
    if tables.keys() != {"RANDOM_PICK", "ITEM", "EMBLEM_LIST", "ACTION_ABILITY", "VIP"}:
        raise ValueError("required shop rule tables are missing")
    return tables


def support_prices(tables):
    abilities = tables["ACTION_ABILITY"]
    prices = {}
    for row in tables["VIP"]:
        matches = [abilities[int(value)] for key, value in row.items()
                   if key.startswith("VIP_EFFECT_") and int(value) in abilities]
        if len(matches) != 1:
            raise ValueError("VIP support price ability is missing or ambiguous")
        price = matches[0]["_param0"]["value"]
        if price <= 0 or price != int(price):
            raise ValueError("VIP support price is not a positive integer")
        prices[int(row["ID"])] = int(price)
    return prices


def wire_rows(rows, fields):
    return [{fields[key]: value.decode("utf-8") if isinstance(value, bytes) else value
             for key, value in row.items()} for row in rows]


def artifact_candidates(goods, candidates, weighted_pools, artifact_items):
    pools = {row["gV"] for row in goods.values() if row["cate"] == 34 and row["gT"] == 300} - weighted_pools
    result = {}
    for pool in sorted(pools):
        rows = candidates.get(pool, [])
        if not rows or len({row["value"] for row in rows}) != len(rows) or any(
                row["Type"] != 100 or row["qty"] != 1 or row["value"] not in artifact_items for row in rows):
            raise ValueError(f"unexpected artifact shop candidate in pool {pool}")
        # The source table gives exact outcomes. It does not give shop draw odds.
        result[pool] = [outcome(row) for row in sorted(rows, key=lambda row: row["value"])]
    return result


def localized_guarantees(path, goods):
    import UnityPy

    # An item family and exact grade are taken from the product description.
    # ISO-8 grade 10 is six stars plus four awakenings in the item catalog.
    patterns = (
        ("必得1张★5 漫画卡片！", {106}, 5),
        ("100%获得5★强化乌鲁！", {108}, 5),
        ("必得1个6★（4觉醒）宇宙能源！", set(range(200, 208)), 10),
    )
    wanted = {f"GOODS_DESC_{key}": key for key, row in goods.items() if row["gT"] == 300 and row["gQ"] == 9}
    rules = {}
    for obj in UnityPy.load(str(path)).objects:
        if obj.type.name != "MonoBehaviour":
            continue
        table = obj.read_typetree()
        if "keyTable" not in table:
            continue
        keys, values = table["keyTable"], table["valueTable"]
        text = dict(zip(values["keys"], values["values"], strict=True))
        for key, reference in zip(keys["keys"], keys["values"], strict=True):
            if key not in wanted or "获得10" not in text[reference]:
                continue
            for pattern, types, grade in patterns:
                if pattern in text[reference]:
                    rules[wanted[key]] = (types, grade)
    return rules


def distinct_candidates(rows):
    distinct = {(row["Type"], row["value"], row["qty"]) for row in rows}
    if any(row["Type"] <= 0 or row["value"] < 0 or row["qty"] <= 0 for row in rows) or len(distinct) != len(rows):
        return []
    return [outcome(row) for row in sorted(rows, key=lambda row: tuple(outcome(row).values()))]


def build(rows, version, digest, catalog, tables, bundle_digest, companions, localization):
    source = unique(rows, lambda r: r[1], "shop goods")
    if any(not isinstance(key, int) or key <= 0 for key in source):
        raise ValueError("invalid shop goods ID")
    if set().union(*(row.keys() for row in rows)) != set(FIELDS) | {46}:
        raise ValueError("shop cache fields do not match the target ShopItemData contract")
    fields = FIELDS | {46: "webLink"}
    goods = {
        key: {fields[field]: value.decode("utf-8") if isinstance(value, bytes) else value
              for field, value in row.items() if field != 10}
        for key, row in sorted(source.items()) if row[4] != 6 and (row[2], row[27]) != (7, 700)
    }
    selectors = {row["gV"] for row in goods.values() if row["gT"] == 307}
    draws = {row["gV"] for row in goods.values() if row["gT"] == 300}
    candidates = multimap(tables["RANDOM_PICK"])
    emblem_ids = tables["EMBLEM_LIST"]
    partition = catalog["partitions"]["4"]["0"]["0"]
    if partition["probVersion"] != catalog["probVersion"] or partition["categoryType"] != 4:
        raise ValueError("invalid public shop probability partition")
    published = {}
    for group in partition["groups"]:
        start = group["start"]
        published.setdefault(group["c2"], []).append(partition["rows"][start:start + group["count"]])
    advantage, advantage_digest = companions["PICK_ADVANTAGE"]
    menus, menu_digest = companions["SHOP_MENU_DATA_LIST"]
    bundles, bundle_digest_cache = companions["BUNDLE_SHOP_DATA"]
    relays, relay_digest = companions["RELAY_SHOP_DATA"]
    conditions, condition_digest = companions["SHOP_CONDITION_LIST"]
    weighted = {}
    for pool in sorted(draws):
        rows_for_pool = candidates.get(pool, [])
        public = published.get(pool, [])
        # Published currency entries use 1 for gold, while the static and
        # purchase result carry a type-3 resource with a value of 0.
        verified = match_odds(rows_for_pool, public) or match_odds(rows_for_pool, public, gold_value=1)
        if verified:
            weighted[pool] = verified
    items = tables["ITEM"]
    artifacts = artifact_candidates(goods, candidates, weighted.keys(), {k for k, r in items.items() if r["itemType"] == 8})
    unweighted = {pool: pool_rewards for pool in sorted(draws - published.keys() - artifacts.keys())
                  if (pool_rewards := distinct_candidates(candidates.get(pool, [])))}
    guaranteed = {}
    for goods_id, (types, grade) in localized_guarantees(localization, goods).items():
        pool = goods[goods_id]["gV"]
        eligible = [row for row in candidates.get(pool, []) if row["Type"] == 100 and row["value"] in items and
                    items[row["value"]]["itemType"] in types and items[row["value"]]["grade"] == grade]
        if eligible:
            guaranteed[goods_id] = distinct_candidates(eligible)
    return dict(
        sourceVersion=catalog["clientVersion"], clientBuild=catalog["clientBuild"], sourceShopVersion=version,
        sourceSha256=digest, bundleSha256=bundle_digest, probabilityRevision=catalog["probVersion"],
        localizationSha256=hashlib.sha256(localization.read_bytes()).hexdigest(),
        sourceCount=len(rows), billingCount=sum(row[4] == 6 for row in rows),
        uniformCount=sum(row[4] != 6 and (row[2], row[27]) == (7, 700) for row in rows),
        advantageSourceSha256=advantage_digest,
        advantageGoods=sorted({r[field] for r in advantage for field in (2, 11) if r.get(field, 0)}),
        menuSourceSha256=menu_digest, bundleCacheSourceSha256=bundle_digest_cache,
        relaySourceSha256=relay_digest, conditionSourceSha256=condition_digest,
        conditionalGoods=sorted({row[1] for row in relays} | {row[2] for row in conditions}),
        menus=wire_rows(menus, dict(enumerate(
            ("smid", "smor", "smme", "smsme", "smca", "smic", "smsi", "smso", "smmt", "smyn"), 1))),
        bundles=wire_rows(bundles, dict(enumerate(
            ("bID", "bi", "bt", "gID1", "gID2", "gID3", "gID4", "gID5"), 1))),
        supportHeroPrices=support_prices(tables), goods=goods,
        draws=weighted,
        artifactCandidates=artifacts, equalCandidates=unweighted, guaranteedCandidates=guaranteed,
        emblemCandidates={pool: [outcome(row) for row in candidates[pool]]
                          for pool in sorted(candidates)
                          if all(row["Type"] == 100 and row["value"] in emblem_ids for row in candidates[pool])},
        selectors={pool: [outcome(row) for row in candidates[pool]]
                   for pool in sorted(selectors & candidates.keys())},
    )


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", type=Path, required=True)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--probabilities", type=Path, required=True)
    parser.add_argument("--localization", type=Path, help="Simplified Chinese text bundle next to --bundle by default.")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    with gzip.open(args.probabilities, "rt", encoding="utf-8") as stream:
        catalog = json.load(stream)
    rows, version, digest = read_snapshot(args.archive, catalog["clientVersion"])
    prefs = read_preferences(args.archive, {"PICK_ADVANTAGE", "SHOP_MENU_DATA_LIST", "BUNDLE_SHOP_DATA",
                                           "RELAY_SHOP_DATA", "SHOP_CONDITION_LIST"})
    companions = {key: decode_cache(value) for key, value in prefs.items()}
    result = build(rows, version, digest, catalog, read_sources(args.bundle),
                   hashlib.sha256(args.bundle.read_bytes()).hexdigest(), companions,
                   args.localization or args.bundle.with_name("localization_zh_cn"))
    body = json.dumps(result, sort_keys=True, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode()
    artifact = gzip.compress(body + b"\n", mtime=0)
    args.output.write_bytes(artifact)
    print(f"{len(result['goods'])} goods, {len(result['draws'])} published pools, "
          f"{len(result['equalCandidates']) + len(result['artifactCandidates'])} equal candidates, "
          f"{len(result['selectors'])} selector pools, SHA-256 {hashlib.sha256(artifact).hexdigest()}")


if __name__ == "__main__":
    main()
