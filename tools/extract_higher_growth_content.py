"""Build current tier/potential/level data, reusing openmff's table semantics.

No runtime dependency on openmff. All three potential bands are enumerated from
GAME_CONFIG; fixed 12.2 hero counts and old whitelist checks are not imported.
"""

import argparse
import base64
import csv
import hashlib
import io
import json
from pathlib import Path


TABLES = {"HERO_LIST", "HERO_POTENTIAL", "GAME_CONFIG", "ITEM", "HERO_STATUS",
          "LEVELUP_MATERIAL_EXP"}


def build(tables: dict, tier_text: str, source_hash: str) -> dict:
    config = tables["GAME_CONFIG"]
    items = {r["itemID"]: r for r in tables["ITEM"]["values"]}
    raw_heroes = tables["HERO_LIST"]["values"]
    heroes = {}
    for row in raw_heroes:
        key = str(row["heroId"])
        if key in heroes:
            raise ValueError(f"Duplicate hero {key}")
        heroes[key] = {"id": row["heroId"], "group": row["groupId"], "tier": row["tier"],
                       "grade": row["grade"], "uniform": row["uniformGroupId"],
                       "visible": row["isVisible"] == 1, "growType": row["growType"],
                       "status": row["statusId"], "maximumLevel": row["limitLV"],
                       "next": row["nextTierHeroId"], "nextTier": row["nextTier"],
                       "potentialAwaken": row["potential_awaken"],
                       "skills": row["skillIds"]}
    for row in heroes.values():
        if row["next"]:
            target = heroes.get(str(row["next"]))
            if target is None or target["group"] != row["group"] or target["tier"] != row["nextTier"]:
                raise ValueError(f"Invalid tier successor {row['id']}")
            if row["grade"] >= 6 and (target["grade"] != row["grade"] or target["uniform"] != row["uniform"]):
                raise ValueError(f"Changed tier identity {row['id']}")

    tier_rules = {}
    raw_tier = list(csv.DictReader(io.StringIO(tier_text), delimiter="\t"))
    expected = {"HERO_GROUP_ID", "REQ_COIN", "REQ_TIER"} | {
        f"MATERIAL_{kind}_{i}" for kind in ("ID", "QTY") for i in range(1, 6)}
    if not raw_tier or set(raw_tier[0]) != expected:
        raise ValueError("Unexpected HERO_TIER_UP columns")
    for row in raw_tier:
        group, tier = int(row["HERO_GROUP_ID"]), int(row["REQ_TIER"])
        key = f"{group}:{tier}"
        if key in tier_rules:
            raise ValueError(f"Duplicate tier rule {key}")
        materials = []
        for slot in range(1, 6):
            item, count = int(row[f"MATERIAL_ID_{slot}"]), int(row[f"MATERIAL_QTY_{slot}"])
            if (item == 0) != (count == 0) or item < 0 or count < 0:
                raise ValueError(f"Invalid tier material {key}:{slot}")
            if item:
                materials.append({"id": item, "type": items[item]["itemType"], "quantity": count})
        tier_rules[key] = {"coin": int(row["REQ_COIN"]), "materials": materials}

    limits = [config[name] for name in ("FIRST_POTENTIAL_MAX_LEVEL", "SECOND_POTENTIAL_MAX_LEVEL",
                                       "THIRD_POTENTIAL_MAX_LEVEL")]
    if not 0 < limits[0] < limits[1] < limits[2]:
        raise ValueError("Invalid potential bands")
    bands = [(0, limits[0]), (limits[0], limits[1]), (limits[1], limits[2])]
    rows = {}
    for r in tables["HERO_POTENTIAL"]["list"]:
        key = f"{r['heroGroupID']}:{r['potentialGrade']}"
        if key in rows:
            raise ValueError(f"Duplicate potential {key}")
        rows[key] = r
    potential = {}
    for key, r in rows.items():
        grade, group = r["potentialGrade"], r["heroGroupID"]
        band = next((i for i, (lo, hi) in enumerate(bands, 1) if lo < grade <= hi), None)
        if band is None:
            raise ValueError(f"Unknown potential band {key}")
        lo, hi = bands[band - 1]
        for required in range(lo + 1, hi + 1):
            if f"{group}:{required}" not in rows:
                raise ValueError(f"Incomplete potential band {key}:{required}")
        materials = [{"id": m["potentialItem"], "type": items[m["potentialItem"]]["itemType"],
                      "points": m["potentialProb"]} for m in r["heroPotentialItemList"]]
        if grade < hi and (r["probPoint"] <= 0 or r["price"] < 0
                           or any(m["points"] <= 0 for m in materials)):
            raise ValueError(f"Invalid potential enhancement {key}")
        potential[key] = {"band": band, "grade": grade, "searchPoints": r["potentialSearchProb"],
                          "requiredLevel": r["heroReqLevel"], "maximumLevel": r["heroMaxLevel"],
                          "successPoints": r["probPoint"], "coinPerPercent": r["price"],
                          "fragmentExp": r["heroMapExp"], "ownFragmentExp": r["heroMapBonusExp"],
                          "materials": materials}
    thresholds = {}
    for row in tables["HERO_STATUS"]["values"]:
        key = f"{row['StatusID']}:{row['_Grade']['value']}:{row['_Level']['value']}"
        if key in thresholds:
            raise ValueError(f"Duplicate EXP threshold {key}")
        thresholds[key] = row["_Exp"]["value"]
    level_materials = {}
    for row in tables["LEVELUP_MATERIAL_EXP"]["values"]:
        for band, field in enumerate(("awakeningMaterialExp", "awakening2ndMaterialExp",
                                      "awakening3rdMaterialExp"), 1):
            if row[field] <= 0:
                continue
            key = f"{band}:{row['growType']}:{row['materialId']}"
            if key in level_materials:
                raise ValueError(f"Duplicate level material {key}")
            level_materials[key] = row[field]
    fragments = {}
    for row in raw_heroes:
        item = row["heroMapId"]
        if items.get(item, {}).get("itemType") != 100:
            continue
        if str(item) in fragments and fragments[str(item)] != row["groupId"]:
            raise ValueError(f"Ambiguous hero fragment {item}")
        fragments[str(item)] = row["groupId"]
    required_constants = ("REQ_POTENTIAL_SEARCH_TIER", "REQ_POTENTIAL_SEARCH_LEVEL",
                          "REQ_POTENTIAL_SEARCH_GRADE", "REQ_POTENTIAL_SEARCH_MASTERY",
                          "REQ_POTENTIAL_SEARCH_GEAR", "REQ_INFINITY_UPGRADE_LEVEL",
                          "REQ_INFINITY_UPGRADE_GEAR", "REQ_INFINITY_UPGRADE_LEVEL_TIER4",
                          "REQ_INFINITY_UPGRADE_GEAR_TIER4", "REQ_INFINITY_UPGRADE_SKILL_TIER4")
    return {"sourceVersion": "12.4.1", "bundleSha256": source_hash,
            "potentialLimits": limits, "constants": {k: config[k] for k in required_constants},
            "heroes": heroes, "tiers": tier_rules, "potentials": potential,
            "thresholds": thresholds, "levelMaterials": level_materials, "fragments": fragments}


def extract(bundle: Path, output: Path):
    import UnityPy
    tables, tier_text = {}, None
    for obj in UnityPy.load(str(bundle)).objects:
        if obj.type.name == "MonoBehaviour":
            tree = obj.read_typetree()
            if tree.get("m_Name") in TABLES:
                if tree["m_Name"] in tables:
                    raise ValueError("Duplicate table")
                tables[tree["m_Name"]] = tree
        elif obj.type.name == "TextAsset":
            data = obj.read()
            if data.m_Name == "HERO_TIER_UP":
                if tier_text is not None:
                    raise ValueError("Duplicate HERO_TIER_UP")
                tier_text = base64.b64decode(data.m_Script, validate=True).decode("utf-16")
    if tables.keys() != TABLES or tier_text is None:
        raise ValueError(f"Missing higher growth tables: {TABLES - tables.keys()}")
    result = build(tables, tier_text, hashlib.sha256(bundle.read_bytes()).hexdigest())
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(result, ensure_ascii=False, separators=(",", ":")) + "\n", encoding="utf8")
    print(json.dumps({k: len(result[k]) for k in ("heroes", "tiers", "potentials", "thresholds", "levelMaterials")}
                     | {"bands": result["potentialLimits"], "sha256": hashlib.sha256(output.read_bytes()).hexdigest()}))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    extract(args.bundle, args.output)
