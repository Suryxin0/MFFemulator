"""Extract target card identity, costs, collection and static option groups."""
import argparse
import gzip
import hashlib
import json
from pathlib import Path

from extract_artifact_content import keyed, multimap, unique

TABLES = {"GAME_CONFIG", "ITEM", "CARD_LIST", "CARD_QUALITY", "CARD_BOOK", "CARD_PRICE",
          "CARD_PRICE_OPTION_FIX", "CARD_AWAKEN", "CARD_CONTENTS", "CARD_MISSION", "RANDOM_OPTION", "ITEM_CONVERT"}


def build(tables, digest, version):
    item = keyed(tables["ITEM"])
    items = {i: dict(id=i, grade=r["grade"], group=r["itemGroup"], baseId=r["useValue"], sell=r["sellPrice"])
             for i, r in sorted(item.items()) if r["itemType"] == 106}
    groups = unique(tables["CARD_LIST"]["list"], lambda r: r["id"], "card group")
    qualities = unique(tables["CARD_QUALITY"]["list"], lambda r: (r["id"], r["quality"]), "card quality")
    config = tables["GAME_CONFIG"]
    max_quality = config["ComicsCardMaxQuality"]
    if set(groups) != {r["group"] for r in items.values()}:
        raise ValueError("card group catalog differs from ITEM")
    if any(items[row["cardId"]]["group"] != group for group, row in groups.items()):
        raise ValueError("card group anchor differs from ITEM")
    bases = {r["baseId"] for r in items.values()}
    if set(qualities) != {(i, q) for i in bases for q in range(1, max_quality + 1)}:
        raise ValueError("card quality coverage differs from ITEM")
    mapped = {i: [qualities[i, q]["optionGroupIds"] for q in range(1, max_quality + 1)] for i in sorted(bases)}
    awaken = {r["awakenid"]: dict(slot=r["awakengroupid"], quality=r["quality"], options=r["opt"])
              for r in tables["CARD_AWAKEN"]["values"]}
    option_ids = {g for arrays in mapped.values() for row in arrays for g in row} | {r["options"] for r in awaken.values()}
    options = multimap(tables["RANDOM_OPTION"], option_ids)
    if set(options) != option_ids or any(sum(r["prob"] for r in v) != 10000 for v in options.values()):
        raise ValueError("card option references or source weights are invalid")
    books = unique(tables["CARD_BOOK"]["list"], lambda r: r["cardGroup"], "card book")
    if any(not r["cardList"] or any(i not in items for i in r["cardList"] if i) for r in books.values()):
        raise ValueError("card book points to missing ITEM")
    conversions = unique((r for r in tables["ITEM_CONVERT"]["values"] if r["convertItemType"] == 106),
                         lambda r: (r["convertItemGrade"], r["convertValue"]), "card material conversion")
    if any(r["convertValue"] not in (0, 1) or r["convertCost"] < 0 or r["resultItemQty"] <= 0 or
           item.get(r["resultItemId"], {}).get("itemType") != (139 if r["convertValue"] else 130)
           for r in conversions.values()):
        raise ValueError("card conversion output does not match ITEM")
    return dict(schemaVersion=2, sourceVersion=version, bundleSha256=digest,
                conversions=[dict(grade=grade, premium=bool(premium), cost=row["convertCost"],
                                  itemId=row["resultItemId"], quantity=row["resultItemQty"])
                             for (grade, premium), row in sorted(conversions.items())],
                maxQuality=max_quality, maxGrade=config["ComicsCardMaxGrade"],
                secondDeckCost=config["CardDeckUnlockPrice"], coreItem=config["CardAwakenMaterialId"],
                reawakenTickets={i: r["useValue"] for i, r in sorted(item.items()) if r["itemType"] == 346},
                items=items, groups={k: r["cardId"] for k, r in sorted(groups.items())}, qualities=mapped,
                options={k: [[r["type"], r["skillId"], r["min"], r["max"], r["prob"]] for r in v]
                         for k, v in sorted(options.items())},
                books={k: dict(items=[i for i in r["cardList"] if i], ability=r["ability"])
                       for k, r in sorted(books.items())},
                prices={r["grade"]: dict(upgrade=r["upgradeGoldPrice"], convert=r["convertGoldPrice"],
                                         unequip=r["unequipCashPrice"], materials=r["upgradeMaterialCount"],
                                         awaken=r["awakenprice"], rerollGold=r["awakenconvertgold"],
                                         rerollCubes=r["awakenconvertprice"]) for r in tables["CARD_PRICE"]["values"]},
                contents=multimap(tables["CARD_CONTENTS"]),
                optionLock={r["optionfixqty"]: r["optionfixprice"] for r in tables["CARD_PRICE_OPTION_FIX"]["values"]},
                awaken=awaken, missions=tables["CARD_MISSION"]["list"])


def main():
    import UnityPy

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundle", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--version", required=True)
    args = parser.parse_args()
    tables = {}
    for asset in UnityPy.load(str(args.bundle)).objects:
        if asset.type.name != "MonoBehaviour":
            continue
        table = asset.read_typetree()
        name = table.get("m_Name")
        if name in TABLES:
            if name in tables:
                raise ValueError(f"duplicate card table {name}")
            tables[name] = table
    if tables.keys() != TABLES:
        raise ValueError(f"missing card tables {TABLES - tables.keys()}")
    record = build(tables, hashlib.sha256(args.bundle.read_bytes()).hexdigest(), args.version)
    data = (json.dumps(record, separators=(",", ":")) + "\n").encode()
    with args.output.open("wb") as stream:
        with gzip.GzipFile(filename="", fileobj=stream, mode="wb", mtime=0) as compressed:
            compressed.write(data)


if __name__ == "__main__":
    main()
