"""Extract the 12.4.1 emblem and J.A.R.V.I.S. catalogs and cross-check their public draws."""
import argparse
import gzip
import hashlib
import json
from pathlib import Path

from extract_artifact_content import keyed, multimap, unique
from extract_sword_content import probability_groups, read_tables, verify_options


TABLES = {
    "ITEM", "RANDOM_OPTION", "RANDOM_PICK", "EMBLEM_LIST", "EMBLEM_LEVEL", "EMBLEM_COLLECTION",
    "EMBLEM_COLLECTION_REWARD", "EMBLEM_REWARD_SLOT", "TEAM_BUFF_ITEM", "TEAM_BUFF_ITEM_CHANGE",
    "TEAM_BUFF_ITEM_MATERIAL_CHANGE", "TEAM_BUFF_ITEM_MATERIAL_UP", "TEAM_BUFF_ITEM_BREAK",
}


def emblem(tables, items, metadata, published, creation, overrides):
    emblems = unique(tables["EMBLEM_LIST"]["list"], lambda r: r["emblemId"], "emblem")
    levels = unique(tables["EMBLEM_LEVEL"]["list"], lambda r: r["emblemLevel"], "emblem level")
    collections = multimap(tables["EMBLEM_COLLECTION"])
    rewards = multimap(tables["EMBLEM_COLLECTION_REWARD"])
    slots = unique(tables["EMBLEM_REWARD_SLOT"]["values"],
                   lambda r: (r["slotGroupId"], r["level"], r["rewardValue"]), "emblem slot reward")
    if (collections.keys() != rewards.keys()
            or any(r["emblemId"] not in emblems or r["collectionId"] != k for k, rows in collections.items() for r in rows)
            or any(r["mapId"] not in items or r["emblemToMapQty"] < 1 for r in emblems.values())
            or levels.keys() != set(range(1, max(levels) + 1))):
        raise ValueError("incomplete emblem level, collection or material definitions")
    groups = {}
    for (group, level, item), row in slots.items():
        if row["rewardType"] != 100 or item not in items or row["rewardQty"] < 1:
            raise ValueError("invalid emblem support reward")
        groups.setdefault(group * 100 + level, []).append(row)
    if groups.keys() != published.keys():
        raise ValueError("emblem support guide coverage differs from the client table")
    for key, rows in groups.items():
        expected = sorted((2, r["rewardValue"], r["rewardQty"], r["rewardQty"], r["prob"] * 100) for r in rows)
        actual = sorted((r["type"], int(r["value"]), r["min"], r["max"], r["prob"]) for r in published[key])
        if expected != actual or sum(r["prob"] for r in published[key]) != 1_000_000:
            raise ValueError(f"emblem support pool differs for group {key}")
    slot_ids = {rows[0]["slotId"] for rows in groups.values()}
    for group, rows in rewards.items():
        unique(rows, lambda row: row["gradeTotal"], "emblem collection threshold")
        for row in rows:
            kind, value = row["rewardType"], row["rewardValue"]
            if (row["collectionId"] != group or row["rewardQty"] <= 0 or row["gradeTotal"] <= 0
                    or kind not in (100, 300, 307, 801)
                    or (kind == 100 and value not in items) or (kind == 801 and value not in slot_ids)):
                raise ValueError("invalid emblem collection reward reference")
    pools = collection_pools(tables["RANDOM_PICK"], items, rewards, creation, overrides)
    return dict(metadata, schemaVersion=2, emblems=emblems, levels=levels, support=groups, rewards=rewards, pools=pools,
                collections={k: [r["emblemId"] for r in rows] for k, rows in collections.items()})


def collection_pools(table, items, rewards, creation, overrides):
    references = {r["rewardValue"]: r["rewardType"] for rows in rewards.values()
                  for r in rows if r["rewardType"] in (300, 307)}
    candidates = multimap(table, set(references))
    if candidates.keys() != references.keys():
        raise ValueError("missing collection reward pool")
    result = {}
    for pool, rows in sorted(candidates.items()):
        kind = references[pool]
        if items[pool]["itemType"] != kind or items[pool]["useValue"] != pool:
            raise ValueError(f"collection pool does not match ITEM {pool}")
        by_item = unique(rows, lambda r: r["value"], "collection pool candidate")
        if any(r["Type"] != 100 or r["qty"] != 1 or r["value"] not in items for r in rows):
            raise ValueError(f"unexpected reward candidate in collection pool {pool}")
        if kind == 307:
            weights, source = {}, "choice"
        else:
            matches = [r for r in creation if r["c2"] == pool]
            if matches:
                expected = sorted((v, row["qty"], row["qty"]) for v, row in by_item.items())
                actual = sorted((int(r["value"]), r["min"], r["max"]) for r in matches)
                if actual != expected or any(r["cType"] != 4 or r["type"] != 2 for r in matches):
                    raise ValueError(f"published pool differs from collection candidates {pool}")
                if str(pool) in overrides:
                    raise ValueError(f"remove local overrides for published pool {pool}")
                weights, source = {int(r["value"]): r["prob"] for r in matches}, "official"
            else:
                weights = {int(k): v for k, v in overrides.get(str(pool), {}).items()}
                source = "local"
            if weights.keys() != by_item.keys() or min(weights.values()) < 0 or sum(weights.values()) != 1_000_000:
                raise ValueError(f"no complete weights for collection pool {pool}")
        result[pool] = dict(type=kind, source=source, candidates=[
            dict(itemId=r["value"], qty=r["qty"], weight=weights.get(r["value"], 0), highlight=r["highlightCount"],
                 jackpot=r["jackpot"]) for r in rows])
    if {str(p) for p, v in result.items() if v["source"] == "local"} != overrides.keys():
        raise ValueError("unused collection weight override")
    return result


def jarvis(tables, items, metadata, published):
    chips = keyed(tables["TEAM_BUFF_ITEM"])
    if chips.keys() != {key for key, row in items.items() if row["itemType"] in (15, 16)}:
        raise ValueError("J.A.R.V.I.S. chip definitions do not match the item index")
    item_rows = {row["materialId"]: items[row["materialId"]] for row in chips.values()}
    if (len(item_rows) != len(chips) or any(r["itemType"] not in (140, 141) for r in item_rows.values())
            or any(r["slot"] < 1 for r in chips.values())):
        raise ValueError("invalid J.A.R.V.I.S. chip data mapping")
    upgrades = multimap(tables["TEAM_BUFF_ITEM_MATERIAL_UP"])
    reroll = keyed(tables["TEAM_BUFF_ITEM_MATERIAL_CHANGE"])
    changes = multimap(tables["TEAM_BUFF_ITEM_CHANGE"])
    if not (chips.keys() == upgrades.keys() == reroll.keys() == changes.keys()):
        raise ValueError("incomplete J.A.R.V.I.S. upgrade and reroll coverage")
    for item, chip in chips.items():
        levels = {r["upgrade"] for r in upgrades[item]}
        if (levels != set(range(1, max(levels) + 1))
                or {r["upgradeValue"] for r in changes[item]} != (levels | {0})
                or len(upgrades[item]) != len(levels) or len(changes[item]) != len(levels) + 1):
            raise ValueError(f"invalid J.A.R.V.I.S. level ladder for {item}")
        for row in [*upgrades[item], reroll[item]]:
            if (row["teamBuffItemId"] != item or row["gold"] < 0
                    or dict(zip(row["materialIds"], row["materialQtys"], strict=True)).get(chip["materialId"], 0) < 1
                    or any((key == 0 and qty != 0) or (key != 0 and (key not in items or qty < 1))
                           for key, qty in zip(row["materialIds"], row["materialQtys"], strict=True))):
                raise ValueError(f"invalid J.A.R.V.I.S. material for {item}")
    required = {g for rows in changes.values() for r in rows for g in (r["optionGroup1"], r["optionGroup2"]) if g}
    option_rows = multimap(tables["RANDOM_OPTION"], required)
    if required != option_rows.keys() or required != published.keys():
        raise ValueError("J.A.R.V.I.S. option groups differ from the current probability guide")
    for key in sorted(required):
        try:
            verify_options(option_rows[key], published[key])
        except ValueError as error:
            raise ValueError(f"J.A.R.V.I.S. option group {key}: {error}") from error
    breaks = tables["TEAM_BUFF_ITEM_BREAK"]["values"]
    break_map = unique(breaks, lambda row: (row["grade"], row["isPremium"]), "J.A.R.V.I.S. disassembly")
    if any(row["itemId"] not in items or row["itemQty"] < 1 for row in breaks) or any(
            (row["grade"], int(row["itemType"] == 141)) not in break_map for row in item_rows.values()):
        raise ValueError("unmapped J.A.R.V.I.S. disassembly reward")
    return dict(metadata, chips=chips, upgrades=upgrades, reroll=reroll, changes=changes, breaks=breaks,
                options={group: option_rows[group] for group in sorted(option_rows)})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--probabilities", type=Path, required=True)
    parser.add_argument("--output-directory", type=Path, required=True)
    parser.add_argument("--collection-weights", type=Path, required=True)
    args = parser.parse_args()
    with gzip.open(args.probabilities, "rt", encoding="utf-8") as stream:
        catalog = json.load(stream)
    overrides = json.loads(args.collection_weights.read_text(encoding="utf-8"))
    creation = catalog["partitions"]["4"]["0"]["0"]
    if overrides["sourceVersion"] != catalog["clientVersion"] or creation["probVersion"] != catalog["probVersion"]:
        raise ValueError("collection pool source versions differ")
    tables = read_tables(args.bundle, TABLES)
    items = keyed(tables["ITEM"])
    metadata = dict(schemaVersion=1, sourceVersion=catalog["clientVersion"],
                    bundleSha256=hashlib.sha256(args.bundle.read_bytes()).hexdigest(), probabilityRevision=catalog["probVersion"])
    results = {
        "emblem": emblem(tables, items, metadata, probability_groups(catalog, 19), creation["rows"], overrides["pools"]),
        "jarvis": jarvis(tables, items, metadata, probability_groups(catalog, 20)),
    }
    for name, data in results.items():
        body = (json.dumps(data, sort_keys=True, separators=(",", ":"), allow_nan=False) + "\n").encode("utf-8")
        target = args.output_directory / f"{name}-content.json.gz"
        with target.open("wb") as stream, gzip.GzipFile(filename="", fileobj=stream, mode="wb", mtime=0) as zipped:
            zipped.write(body)
        print(f"{name}: SHA-256 {hashlib.sha256(target.read_bytes()).hexdigest()}")


if __name__ == "__main__":
    main()
