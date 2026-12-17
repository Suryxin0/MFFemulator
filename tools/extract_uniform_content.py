"""Rebuild uniform growth rules from the target text bundle, not the 12.2 catalog."""

import argparse
import hashlib
import json
import math
from collections import defaultdict
from pathlib import Path
from tempfile import NamedTemporaryFile


TABLES = {"ITEM", "HERO_LIST", "UNIFORM", "UNIFORM_UPGRADE", "RANDOM_OPTION", "UNIFORM_RANDOM_OPTION",
          "UNIFORM_SYNERGY", "GAME_CONFIG"}
GRADES = set(range(1, 7))
CONSUMABLE_TYPES = {303, 317, 318, 334, 335}


def keyed(table):
    keys, values = table["keys"], table["values"]
    if len(keys) != len(values) or len(set(keys)) != len(keys):
        raise ValueError(f"invalid keys/values: {table.get('m_Name')}")
    return dict(zip(keys, values, strict=True))


def build(tables, bundle_hash):
    display = keyed(tables["UNIFORM"])
    items = keyed(tables["ITEM"])
    owners = {}
    for row in keyed(tables["HERO_LIST"]).values():
        group, owner = row["uniformGroupId"], row["groupId"]
        if group > 0 and owner > 0:
            if owners.setdefault(group, owner) != owner:
                raise ValueError(f"uniform group {group} maps to multiple heroes")

    upgrades = {}
    grades = defaultdict(set)
    expected_display = set()
    for key, row in sorted(keyed(tables["UNIFORM_UPGRADE"]).items()):
        group, grade = divmod(key, 10)
        item = group if grade == 1 else group + grade * 10_000
        if grade not in GRADES or row["grade"] != grade or item not in display:
            raise ValueError(f"invalid uniform upgrade identity {key}")
        if group not in owners or items.get(group, {}).get("itemType") != 700:
            raise ValueError(f"uniform {group} is missing its hero or ITEM row")
        if item in expected_display:
            raise ValueError(f"ambiguous uniform item {item}")
        expected_display.add(item)
        grades[group].add(grade)
        required = row["requiredItemId"]
        exp, coin, option_cost = row["upgradeExp"], row["upgradeCost"], row["optionChangeCost"]
        option_group = row["optionGroupId"]
        if len(row["material"]) != 5 or len(row["materialQty"]) != 5:
            raise ValueError(f"invalid material positions for {key}")
        materials = []
        for material, qty in zip(row["material"], row["materialQty"], strict=True):
            if (material == 0) != (qty == 0) or qty < 0 or (material and material not in items):
                raise ValueError(f"invalid material dependency for {key}")
            materials.append({"id": material, "count": qty})
        if grade == 6:
            if exp or coin or required or any(x["id"] for x in materials):
                raise ValueError(f"terminal uniform unexpectedly has promotion costs: {key}")
        elif exp <= 0 or coin < 0 or required not in owners:
            raise ValueError(f"incomplete promotion data for {key}")
        if row["optionNum"] != grade - 1 or option_cost < 0 or (option_group > 0) != (grade > 1):
            raise ValueError(f"invalid option data for {key}")
        upgrades[key] = {
            "group": group, "grade": grade, "heroGroup": owners[group], "item": item,
            "exp": exp, "coin": coin, "requiredUniform": required, "materials": materials,
            "optionGroup": option_group, "optionCost": option_cost,
        }
    if not grades or any(found != GRADES for found in grades.values()):
        raise ValueError("incomplete uniform grade chain")
    if expected_display != set(display):
        raise ValueError("UNIFORM and UNIFORM_UPGRADE display coverage differ")

    needed = {row["optionGroup"] for row in upgrades.values()} - {0}
    table = tables["RANDOM_OPTION"]
    keys, counts, values = table["keys"], table["counts"], table["values"]
    if len(keys) != len(counts) or len(set(keys)) != len(keys) or min(counts, default=-1) < 0 or sum(counts) != len(values):
        raise ValueError("invalid RANDOM_OPTION multimap")
    pools = {}
    offset = 0
    for key, count in zip(keys, counts, strict=True):
        if key in needed:
            source = values[offset:offset + count]
            if (not source or len({r["id"] for r in source}) != count
                    or sum(r["prob"] for r in source) != 10_000
                    or any(r["prob"] <= 0 or not 0 <= r["min"] <= r["max"] or r["type"] <= 0 for r in source)):
                raise ValueError(f"invalid uniform option pool {key}")
            pools[key] = [{"id": row["id"], "ability": row["type"], "min": row["min"],
                           "max": row["max"], "weight": row["prob"]} for row in source]
        offset += count
    if needed != set(pools):
        raise ValueError("missing referenced random option pool")

    bonuses = keyed(tables["UNIFORM_RANDOM_OPTION"])
    ability_grades = defaultdict(set)
    for key, value in bonuses.items():
        ability, grade = key >> 4, key & 15
        if ability <= 0 or grade not in GRADES or not math.isfinite(value) or value < 0:
            raise ValueError(f"invalid uniform ability bonus {key}")
        ability_grades[ability].add(grade)
    if (any(found != GRADES for found in ability_grades.values())
            or not {row["ability"] for pool in pools.values() for row in pool} <= set(ability_grades)):
        raise ValueError("incomplete uniform ability bonus data")

    consumables = {}
    for item, row in sorted(items.items()):
        kind = row["itemType"]
        if kind not in CONSUMABLE_TYPES:
            continue
        value = row["useValue"]
        if row["itemID"] != item or value <= 0 or (kind != 303 and value not in GRADES - {1}):
            raise ValueError(f"invalid uniform consumable {item}")
        consumables[item] = {"type": kind, "value": value}
    if {row["type"] for row in consumables.values()} != CONSUMABLE_TYPES:
        raise ValueError("missing uniform consumable family")
    synergy = {}
    for row in keyed(tables["UNIFORM_SYNERGY"]).values():
        left, right = row["uniform_group_1"], row["uniform_group_2"]
        if left == right or left in synergy or right in synergy or left not in grades or right not in grades:
            raise ValueError("ambiguous uniform synergy")
        synergy[left], synergy[right] = right, left
    config = tables["GAME_CONFIG"]
    discount, token = config["UNIFORM_SYNERGY_SALE"], config["UNIFORM_TOKEN_ITEMID"]
    if not 0 <= discount <= 10000 or token not in items:
        raise ValueError("invalid uniform shopping configuration")
    return {
        "sourceVersion": "12.4.1", "bundleSha256": bundle_hash, "sourceTables": sorted(TABLES),
        "upgrades": upgrades, "optionPools": dict(sorted(pools.items())),
        "optionBonuses": dict(sorted(bonuses.items())), "consumables": consumables,
        "synergy": dict(sorted(synergy.items())), "synergyDiscount": discount, "uniformToken": token,
    }


def extract(bundle, output):
    import UnityPy

    tables = {}
    for obj in UnityPy.load(str(bundle)).objects:
        if obj.type.name != "MonoBehaviour":
            continue
        tree = obj.read_typetree()
        name = tree.get("m_Name")
        if name in TABLES:
            if name in tables:
                raise ValueError(f"duplicate table {name}")
            tables[name] = tree
    if tables.keys() != TABLES:
        raise ValueError(f"missing tables: {TABLES - tables.keys()}")
    catalog = build(tables, hashlib.sha256(bundle.read_bytes()).hexdigest())
    data = (json.dumps(catalog, ensure_ascii=False, separators=(",", ":")) + "\n").encode("utf-8")
    output.parent.mkdir(parents=True, exist_ok=True)
    with NamedTemporaryFile(dir=output.parent, delete=False) as staged:
        staged.write(data)
        path = Path(staged.name)
    try:
        path.replace(output)
    finally:
        path.unlink(missing_ok=True)
    print(json.dumps({key: len(catalog[key]) for key in ("upgrades", "optionPools", "optionBonuses", "consumables")}
                     | {"sha256": hashlib.sha256(data).hexdigest()}))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    extract(args.bundle, args.output)
