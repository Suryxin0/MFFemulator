"""Extract target sword rules and verify them against the published option pools."""
import argparse
import gzip
import hashlib
import json
from pathlib import Path

from extract_artifact_content import keyed, multimap, unique


TABLES = {
    "GAME_CONFIG", "ITEM", "ITEM_CONVERT", "RANDOM_OPTION", "SWORD_BREAK", "SWORD_CONTENTS",
    "SWORD_CONVERT", "SWORD_ENCHANT", "SWORD_ENCHANT_ELEMENT", "SWORD_ENCHANT_OPTION", "SWORD_PICK",
    "SWORD_ENCHANT_UNDO", "SWORD_OPTION_FIX",
}


def read_tables(bundle, names):
    import UnityPy

    tables = {}
    for obj in UnityPy.load(str(bundle)).objects:
        if obj.type.name != "MonoBehaviour":
            continue
        table = obj.read_typetree()
        name = table.get("m_Name")
        if name in names:
            if name in tables:
                raise ValueError(f"duplicate table {name}")
            tables[name] = table
    if tables.keys() != names:
        raise ValueError(f"missing tables: {sorted(names - tables.keys())}")
    return tables


def probability_groups(catalog, category):
    partition = catalog["partitions"]["2"][str(category)]["0"]
    if (catalog["schema_version"] != 1 or partition["probVersion"] != catalog["probVersion"]
            or (partition["categoryType"], partition["category1"], partition["category2"]) != (2, category, 0)):
        raise ValueError(f"invalid probability partition {category}")
    groups = {}
    for row in partition["rows"]:
        if (row["cType"], row["c1"]) != (2, category):
            raise ValueError(f"row from another probability partition {category}")
        groups.setdefault(row["c2"], []).append(row)
    return groups


def verify_options(static, published):
    expected = sorted((4 if r["type"] == 99999 else 3, r["skillId"] or r["type"],
                       r["min"], r["max"], r["prob"] * 100) for r in static)
    actual = sorted((r["type"], int(r["value"]), r["min"], r["max"], r["prob"]) for r in published)
    if actual != expected or sum(r["prob"] for r in published) != 1_000_000:
        raise ValueError("published candidates or weights differ from RANDOM_OPTION")


def build(tables, catalog, digest):
    config = tables["GAME_CONFIG"]
    items = keyed(tables["ITEM"])
    blanks = {item_id for item_id, row in items.items() if row["itemType"] == 10}
    if len(blanks) != 1:
        raise ValueError("ambiguous sword blank identity")
    blank = next(iter(blanks))
    enchant = keyed(tables["SWORD_ENCHANT"])
    levels = list(range(1, max(enchant) + 1))
    if enchant.keys() != set(levels) or any(r["level"] != n or r["enchantProb"] != 1_000_000
                                           for n, r in enchant.items()):
        raise ValueError("sword enchant levels or success rule changed")
    forms = unique(keyed(tables["SWORD_CONVERT"]).values(), lambda row: row["type"], "sword form")
    sword = config["SWORD_ITEM_ID"]
    if (forms[0]["convertId"] != sword or forms[0]["level"] != 1
            or {r["convertId"] for r in forms.values()} != {i for i, r in items.items() if r["itemType"] == 11}):
        raise ValueError("sword conversion forms lack current item coverage")
    elements = sorted(forms.keys() - {0})
    if elements != list(range(1, len(elements) + 1)) or any(
            items[forms[e]["convertId"]]["useValue"] != e or forms[e]["level"] != levels[-1] for e in elements):
        raise ValueError("sword forms do not match the element layout")
    picks = keyed(tables["SWORD_PICK"])
    if {(row["type"], row["level"]) for row in picks.values()} != {(e, n) for e in elements for n in levels}:
        raise ValueError("sword pick levels and elements do not match the sword forms")

    choices = unique(tables["SWORD_ENCHANT_OPTION"]["list"], lambda row: (row["type"], row["level"]), "sword option")
    if choices.keys() != {(e, n) for e in elements for n in levels}:
        raise ValueError("incomplete sword option ladder")
    option_rows = multimap(tables["RANDOM_OPTION"], {r["optionGroupId"] for r in choices.values()})
    published = probability_groups(catalog, 12)
    if published.keys() != set(range(1, len(choices) + 1)):
        raise ValueError("sword probability guide has different group coverage")
    for slot, ((e, n), row) in enumerate(sorted(choices.items()), 1):
        try:
            verify_options(option_rows[row["optionGroupId"]], published[slot])
        except ValueError as error:
            raise ValueError(f"sword element {e}, level {n}: {error}") from error
    runes = {i for i, r in items.items() if r["itemType"] == 134}
    rules = unique(tables["SWORD_ENCHANT_ELEMENT"]["values"], lambda row: (row["itemId"], row["level"]), "sword rune")
    if rules.keys() != {(r, n) for r in runes for n in levels}:
        raise ValueError("sword element rules do not match the current runes")
    weights = {r: {n: [rules[r, n][f"prob{e}"] for e in elements] for n in levels} for r in sorted(runes)}
    if any(sum(w) != 1_000_000 or min(w) < 0 for ladder in weights.values() for w in ladder.values()):
        raise ValueError("invalid sword element weights")

    breaks = keyed(tables["SWORD_BREAK"])
    if breaks.keys() != set(levels) or any(r["rewardId"] not in runes for r in breaks.values()):
        raise ValueError("invalid sword disassembly catalog")
    conversion = multimap(tables["ITEM_CONVERT"])[11]
    if len(conversion) != 1 or conversion[0]["convertItemGrade"] != levels[-1] or conversion[0]["convertValue"] != 0:
        raise ValueError("changed sword material conversion rules")
    growth_materials = {item_id for item_id, row in items.items() if row["itemType"] == 12}
    if growth_materials != {conversion[0]["resultItemId"]} or any(items[i]["grade"] != levels[-1] for i in growth_materials):
        raise ValueError("sword conversion result does not match the growth material")
    undo = keyed(tables["SWORD_ENCHANT_UNDO"])
    fixes = keyed(tables["SWORD_OPTION_FIX"])
    sellable = blanks | {r["convertId"] for r in forms.values()} | growth_materials
    return dict(schemaVersion=3, sourceVersion=catalog["clientVersion"], bundleSha256=digest,
                probabilityRevision=catalog["probVersion"], blankId=blank, swordId=sword, maxLevel=levels[-1],
                sellPrices={i: items[i]["sellPrice"] for i in sorted(sellable)},
                forms={e: row["convertId"] for e, row in sorted(forms.items())},
                picks={i: dict(level=row["level"], element=row["type"]) for i, row in picks.items()},
                enchant=enchant, runeWeights=weights, breaks=breaks, conversion=conversion[0],
                optionGroups={e: {n: choices[e, n]["optionGroupId"] for n in levels} for e in elements},
                options={group: option_rows[group] for group in sorted(option_rows)},
                undoItemId=config["SWORD_ENCHANT_UNDO_ITEM_ID"], undoLimit=config["SWORD_ENCHANT_UNDO_MAX"],
                undoCosts={n: r["cost"] for n, r in undo.items()},
                batchLimit=config["SWORD_ENCHANT_ALL_MAX"], breakLimit=config["SWORD_BREAK_LIMIT"],
                rerollGold=config["SWORD_OPTION_CHANGE_COST"],
                fixPrices={n: r["optionFixPrice"] for n, r in fixes.items()},
                contents=multimap(tables["SWORD_CONTENTS"]))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--probabilities", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    with gzip.open(args.probabilities, "rt", encoding="utf-8") as stream:
        catalog = json.load(stream)
    data = build(read_tables(args.bundle, TABLES), catalog, hashlib.sha256(args.bundle.read_bytes()).hexdigest())
    body = (json.dumps(data, sort_keys=True, separators=(",", ":"), allow_nan=False) + "\n").encode("utf-8")
    args.output.write_bytes(body)
    print(f"{len(data['options'])} option groups, SHA-256 {hashlib.sha256(body).hexdigest()}")


if __name__ == "__main__":
    main()
