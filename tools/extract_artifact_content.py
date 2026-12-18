"""Extract the 12.4.1 artifact ledger and selectors; never infer primary weights."""
import argparse
import hashlib
import json
import os
from pathlib import Path
from tempfile import NamedTemporaryFile

TABLES = {"GAME_CONFIG", "HERO_LIST", "ITEM", "ITEM_CONVERT", "PRIVATE_GEAR", "PRIVATE_GEAR_BREAK",
          "PRIVATE_GEAR_ENCHANT", "PRIVATE_GEAR_OPTION", "PRIVATE_GEAR_TRANS", "RANDOM_OPTION"}
PRIMARY_SCALE = 1_000_000
OPTION_SCALE = 10_000
ARTIFACT_TYPE = 8
DUST_TYPE = 129
REROLL_MATERIAL_TYPE = 137


def unique(rows, key, label):
    index = {}
    for row in rows:
        ident = key(row)
        if ident in index:
            raise ValueError(f"duplicate {label} row: {ident}")
        index[ident] = row
    return index


def keyed(data):
    name = data.get("m_Name")
    keys = data["keys"]
    result = dict(zip(keys, data["values"], strict=True))
    if len(keys) != len(result):
        raise ValueError(f"duplicate {name} keys")
    return result


def multimap(data, keep=None):
    name = data.get("m_Name")
    keys, counts, rows = data["keys"], data["counts"], data["values"]
    if len(keys) != len(counts) or len(set(keys)) != len(keys) or any(c <= 0 for c in counts) or sum(counts) != len(rows):
        raise ValueError(f"malformed {name} multimap")
    result = {}
    pos = 0
    for key, count in zip(keys, counts, strict=True):
        if keep is None or key in keep:
            result[key] = rows[pos:pos + count]
        pos += count
    return result


def load_tables(bundle):
    import UnityPy

    tables = {}
    for obj in UnityPy.load(str(bundle)).objects:
        if obj.type.name != "MonoBehaviour":
            continue
        data = obj.read_typetree()
        name = data.get("m_Name")
        if name in TABLES:
            if name in tables:
                raise ValueError(f"duplicate asset {name}")
            tables[name] = data
    if tables.keys() != TABLES:
        raise ValueError(f"missing tables: {sorted(TABLES - tables.keys())}")
    return tables


def build(tables, digest):
    config = tables["GAME_CONFIG"]
    max_grade = config["ARTIFACT_MAX_GRADE"]
    max_level = config["PRIVATE_GEAR_LEVEL_MAX"]
    dust = config["PRIVATE_GEAR_BREAK_ITEM"]
    change_grade = config["PRIVATE_GEAR_CHANGE_GRADE"]
    grades = set(range(1, max_grade + 1))
    levels = set(range(max_level + 1))
    if not grades or not levels or change_grade not in grades:
        raise ValueError("invalid artifact grade and level limits")
    item_rows = keyed(tables["ITEM"])
    heroes = {row["groupId"] for row in keyed(tables["HERO_LIST"]).values()}
    templates = multimap(tables["PRIVATE_GEAR"])
    if templates.keys() != {k for k, r in item_rows.items() if r["itemType"] == ARTIFACT_TYPE}:
        raise ValueError("PRIVATE_GEAR does not cover exactly the current artifact items")
    if item_rows[dust]["itemType"] != DUST_TYPE:
        raise ValueError("artifact dust not recognized")

    items, needed_groups = {}, set()
    weight_sets = set()
    for ident, choices in sorted(templates.items()):
        row = item_rows[ident]
        hero, grade, sell = row["useValue"], row["grade"], row["sellPrice"]
        if row["itemID"] != ident or row["maxStackCount"] != 1 or grade not in grades or sell < 0 or (hero and hero not in heroes):
            raise ValueError(f"invalid artifact template {ident}")
        possible = {}
        weights = {}
        for x in choices:
            ability, public, private = x["abilityId"], x["publicOptGroup"], x["privateOptGroup"]
            if x["privateGearId"] != ident or ability <= 0 or ability in possible or public <= 0 or private < 0 or x["prob"] < 0:
                raise ValueError(f"invalid artifact primary option {ident}")
            possible[ability] = dict(ability=ability, publicGroup=public, privateGroup=private)
            weights[ability] = x["prob"]
            needed_groups.add(public)
            if private:
                needed_groups.add(private)
        weight_sets.add(tuple(sorted(weights.items())))
        items[ident] = dict(id=ident, grade=grade, heroGroup=hero, sell=sell, primary=possible)
    if not items:
        raise ValueError("no artifact templates")
    # In this target the server-owned primary probabilities are placeholders.
    # Reject any different layout instead of silently assigning uniform weights.
    if len(weight_sets) != 1 or any(n != 0 for choices in weight_sets for _, n in choices):
        raise ValueError("primary probability layout changed; verify source before importing")

    option_groups = {}
    options = multimap(tables["RANDOM_OPTION"], needed_groups)
    if options.keys() != needed_groups:
        raise ValueError("missing artifact RANDOM_OPTION groups")
    for k, rows in sorted(options.items()):
        if (len({x["id"] for x in rows}) != len(rows) or sum(x["prob"] for x in rows) != OPTION_SCALE or
                any(x["id"] <= 0 or x["type"] <= 0 or x["skillId"] <= 0 or x["min"] > x["max"] or x["prob"] < 0
                    for x in rows)):
            raise ValueError(f"invalid artifact option group {k}")
        option_groups[k] = [dict(id=x["id"], type=x["type"], skillId=x["skillId"],
                                 min=x["min"], max=x["max"], weight=x["prob"]) for x in rows]

    grade_rows = unique(tables["PRIVATE_GEAR_OPTION"]["list"], lambda x: (x["privateGearGrade"], x["level"]), "artifact grade/level")
    if grade_rows.keys() != {(g, n) for g in grades for n in levels} or any(x["optionValue"] <= 0 for x in grade_rows.values()):
        raise ValueError("invalid artifact primary stat ladder")
    grade_levels = {g: {n: grade_rows[g, n]["optionValue"] for n in sorted(levels)} for g in sorted(grades)}

    enchant = {}
    source_enchant = keyed(tables["PRIVATE_GEAR_ENCHANT"])
    if source_enchant.keys() != levels:
        raise ValueError("artifact enhancement levels missing")
    for n, row in sorted(source_enchant.items()):
        cost, mat, minimum, maximum = (row["enchantCost"], row["materialPoint"],
                                     row["enchantPointMin"], row["enchantPointMax"])
        if (row["privateGearLevel"] != n or
                (any((cost, mat, minimum, maximum)) if n == max_level else
                 not (cost > 0 and mat > 0 and 0 < minimum <= maximum <= PRIMARY_SCALE))):
            raise ValueError(f"invalid artifact enhancement level {n}")
        enchant[n] = dict(coin=cost, materialPoint=mat, minimum=minimum, maximum=maximum)

    disassembly = {}
    breaks = keyed(tables["PRIVATE_GEAR_BREAK"])
    if breaks.keys() != grades:
        raise ValueError("artifact disassembly grades missing")
    for g, row in sorted(breaks.items()):
        if (row["privateGearGrade"] != g or row["rewardValue"] != dust or row["rewardQty"] <= 0 or
                row["breakGold"] < 0 or row["changeGold"] < 0 or (row["changeGold"] > 0) != (g >= change_grade)):
            raise ValueError(f"invalid artifact disassembly grade {g}")
        disassembly[g] = dict(coin=row["breakGold"], changeCoin=row["changeGold"],
                              itemId=row["rewardValue"], qty=row["rewardQty"])

    conversion = {}
    conv_rows = unique(multimap(tables["ITEM_CONVERT"])[ARTIFACT_TYPE],
                       lambda x: x["convertItemGrade"], "artifact convert")
    if conv_rows.keys() != {g for g in grades if g >= change_grade}:
        raise ValueError("artifact conversion grade coverage changed")
    for g, row in sorted(conv_rows.items()):
        outcome = item_rows[row["resultItemId"]]
        if (row["convertItemType"] != ARTIFACT_TYPE or row["convertValue"] != 0 or row["convertCost"] < 0 or
                row["resultItemQty"] <= 0 or outcome["itemType"] != REROLL_MATERIAL_TYPE or outcome["grade"] != g):
            raise ValueError(f"invalid artifact conversion grade {g}")
        conversion[g] = dict(coin=row["convertCost"], itemId=row["resultItemId"], qty=row["resultItemQty"])

    transfer = {}
    source_transfer = multimap(tables["PRIVATE_GEAR_TRANS"])
    if source_transfer.keys() != levels - {0}:
        raise ValueError("artifact transfer levels missing")
    for n, rows in sorted(source_transfer.items()):
        if (len({x["transLevel"] for x in rows}) != len(rows) or sum(x["prob"] for x in rows) != PRIMARY_SCALE or
                any(x["privateGearLevel"] != n or not 0 <= x["transLevel"] <= n or x["prob"] <= 0 for x in rows)):
            raise ValueError(f"invalid artifact transfer level {n}")
        transfer[n] = [dict(level=row["transLevel"], weight=row["prob"]) for row in rows]

    remove = {g: config[f"PRIVATE_GEAR_REMOVE_PRICE_{g}"] for g in sorted(grades)}
    unlock, dust_points, limit, progress = (config["UNLOCK_PRIVATE_STAGE"], config["PRIVATE_GEAR_BREAK_MATERIAL"],
                                            config["PRIVATE_GEAR_BREAK_LIMIT"], config["PRIVATE_GEAR_ENCHANT_OPT"])
    if any(n < 0 for n in remove.values()) or min(unlock, dust_points, limit) <= 0 or not 0 <= progress <= PRIMARY_SCALE:
        raise ValueError("invalid artifact GAME_CONFIG")
    return dict(schemaVersion=1, sourceVersion="12.4.1", bundleSha256=digest, unlockStage=unlock,
                maxGrade=max_grade, maxLevel=max_level, dustItemId=dust, dustPoints=dust_points,
                breakLimit=limit, changeMinGrade=change_grade, failureProgress=progress, removePrices=remove,
                items=items, optionGroups=option_groups, gradeLevels=grade_levels, enchant=enchant,
                **{"break": disassembly}, convert=conversion, transfer=transfer, primaryWeights={})


def write_catalog(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    with NamedTemporaryFile(dir=path.parent, delete=False) as f:
        f.write((json.dumps(data, separators=(",", ":"), allow_nan=False) + "\n").encode("utf-8"))
        tmp = f.name
    try:
        os.replace(tmp, path)
    finally:
        Path(tmp).unlink(missing_ok=True)
    return hashlib.sha256(path.read_bytes()).hexdigest()


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--bundle", required=True, type=Path)
    p.add_argument("--output", required=True, type=Path)
    a = p.parse_args()
    result = build(load_tables(a.bundle), hashlib.sha256(a.bundle.read_bytes()).hexdigest())
    digest = write_catalog(a.output, result)
    print(f"{len(result['items'])} items, {len(result['optionGroups'])} groups, sha256={digest}")
