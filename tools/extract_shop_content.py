"""Extract 12.4.1 non-billing goods and verify draw outcomes against the public odds."""
import argparse
import base64
import csv
import gzip
import hashlib
import json
from pathlib import Path

from extract_artifact_content import multimap, unique
from extract_uniform_shop import FIELDS, decode_cache, read_preferences, read_snapshot


def outcome(row):
    return dict(type=row["Type"], value=row["value"], quantity=row["qty"],
                highlight=row["highlightCount"], jackpot=row["jackpot"])


def match_odds(candidates, published, *, reward_types=(3, 100), published_type=2):
    # Public type 2 describes an item or resource. The static candidate
    # provides the actual reward type, quantity, highlight and jackpot fields.
    if not candidates or any(r["Type"] not in reward_types for r in candidates):
        return []
    static = {(r["value"], r["qty"]): r for r in candidates}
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
    if tables.keys() != {"RANDOM_PICK", "EMBLEM_LIST", "ACTION_ABILITY", "VIP"}:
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


def build(rows, version, digest, catalog, tables, bundle_digest, companions):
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
    return dict(
        sourceVersion=catalog["clientVersion"], clientBuild=catalog["clientBuild"], sourceShopVersion=version,
        sourceSha256=digest, bundleSha256=bundle_digest, probabilityRevision=catalog["probVersion"],
        sourceCount=len(rows), billingCount=sum(row[4] == 6 for row in rows),
        uniformCount=sum(row[4] != 6 and (row[2], row[27]) == (7, 700) for row in rows),
        advantageSourceSha256=advantage_digest,
        advantageGoods=sorted({r[field] for r in advantage for field in (2, 11) if r.get(field, 0)}),
        menuSourceSha256=menu_digest, bundleCacheSourceSha256=bundle_digest_cache,
        menus=wire_rows(menus, dict(enumerate(
            ("smid", "smor", "smme", "smsme", "smca", "smic", "smsi", "smso", "smmt", "smyn"), 1))),
        bundles=wire_rows(bundles, dict(enumerate(
            ("bID", "bi", "bt", "gID1", "gID2", "gID3", "gID4", "gID5"), 1))),
        supportHeroPrices=support_prices(tables), goods=goods,
        draws={pool: verified for pool in sorted(draws)
               if (verified := match_odds(candidates.get(pool, []), published.get(pool, [])))},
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
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    with gzip.open(args.probabilities, "rt", encoding="utf-8") as stream:
        catalog = json.load(stream)
    rows, version, digest = read_snapshot(args.archive, catalog["clientVersion"])
    prefs = read_preferences(args.archive, {"PICK_ADVANTAGE", "SHOP_MENU_DATA_LIST", "BUNDLE_SHOP_DATA"})
    companions = {key: decode_cache(value) for key, value in prefs.items()}
    result = build(rows, version, digest, catalog, read_sources(args.bundle),
                   hashlib.sha256(args.bundle.read_bytes()).hexdigest(), companions)
    body = json.dumps(result, sort_keys=True, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode()
    artifact = gzip.compress(body + b"\n", mtime=0)
    args.output.write_bytes(artifact)
    print(f"{len(result['goods'])} goods, {len(result['draws'])} weighted pools, "
          f"{len(result['selectors'])} selector pools, SHA-256 {hashlib.sha256(artifact).hexdigest()}")


if __name__ == "__main__":
    main()
