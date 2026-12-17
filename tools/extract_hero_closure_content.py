"""Generate current awakening/transcendence and native-tier base progression data."""

import argparse
import hashlib
import json
from pathlib import Path

TABLES = {"POTENTIAL_AWAKENING", "AWAKENING_SKILL", "HERO_LIST", "HERO_AWAKENING",
          "LEVELUP_MATERIAL_EXP", "HERO_EQUIPMENT", "GAME_CONFIG", "ITEM"}
START_TIERS = {1: 1, 2: 2, 3: 2, 4: 1, 5: 2, 6: 1, 7: 3,
               8: 3, 9: 3, 10: 3, 11: 3, 12: 1, 13: 2, 14: 2}


def build(tables, bundle_sha256):
    item_types = {r["itemID"]: r["itemType"] for r in tables["ITEM"]["values"]}
    heroes = {r["heroId"]: r for r in tables["HERO_LIST"]["values"]}
    visible = [r for r in heroes.values() if r["isVisible"] == 1]

    def cost(row):
        materials = []
        for i in range(1, 4):
            item, quantity = row[f"itemId{i}"], row[f"itemQty{i}"]
            if item == quantity == 0:
                continue
            if item <= 0 or quantity <= 0:
                raise ValueError(f"Malformed material: {item}:{quantity}")
            materials.append({"id": item, "type": item_types[item], "quantity": quantity})
        if row["price"] < 0:
            raise ValueError("Negative coin price")
        return {"coin": row["price"], "materials": materials}

    def unique(rows, key, convert):
        mapped = {}
        for row in rows:
            k = key(row)
            if k in mapped:
                raise ValueError(f"Duplicate content key {k}")
            mapped[k] = convert(row)
        return mapped

    awaken = unique(tables["POTENTIAL_AWAKENING"]["list"], lambda r: f"{r['heroGroupId']}:{r['type']}", cost)
    skills = unique(tables["AWAKENING_SKILL"]["list"], lambda r: r["skillId"], cost)
    paths = {}
    for r in visible:
        other = heroes.get(r["nextTierHeroId"])
        if r["tier"] != 2 or r["grade"] != 6 or not other or other["isVisible"] != 1 or other["potential_awaken"] != 1:
            continue
        skill = r["skillIds"][8]
        if (skill <= 0 or skill % 100 != 1 or other["tier"] != 3 or other["groupId"] != r["groupId"]
                or other["uniformGroupId"] != r["uniformGroupId"] or other["skillIds"][8] != skill):
            raise ValueError(f"Mismatched awakened path: {r['heroId']}")
        if not all(f"{r['groupId']}:{n}" in awaken for n in (1, 2)):
            raise ValueError(f"Missing awakening prices: {r['heroId']}")
        levels = sorted(s % 100 for s in skills if s // 100 == skill // 100)
        if levels != list(range(2, 7)):
            raise ValueError(f"Missing skill upgrade levels: {skill}")
        paths[r["heroId"]] = {"target": other["heroId"], "skill": skill}

    native = [r for r in visible if r["tier"] in (2, 3) and r["tier"] == START_TIERS.get(r["growType"])]
    native_groups = {r["groupId"] for r in native}
    ranks = {r["heroId"]: {"heroId": r["heroId"], "heroGroupId": r["groupId"], "uniformId": r["uniformGroupId"],
                          "tier": r["tier"], "grade": r["grade"], "maximumLevel": r["limitLV"],
                          "mapId": r["heroMapId"], "mapQuantity": r["heroMapCount"], "coinCost": r["evolvePrice"],
                          "skillIds": [i for i in r["skillIds"][:6] if i]}
             for r in native}
    mastery = unique((r for r in tables["HERO_AWAKENING"]["values"] if r["heroGroupId"] in native_groups),
                     lambda r: f"{r['heroGroupId']}:{r['awakeningLevel']}",
                     lambda r: {"coinCost": r["cost"], "mapId": r["heroMapId"], "mapQuantity": r["heroMapCount"],
                                "materialId": r["awakeningItemId"], "materialType": item_types[r["awakeningItemId"]],
                                "materialQuantity": r["awakeningItemCount"]})
    auto_equipment = {r["id"]: {"id": r["id"], "heroGroupId": r["heroGroupId"], "slot": r["equipType"],
                                "rank": r["equipRank"], "requiredLevel": r["equipLevel"], "optionGroup": r["optionGroup"]}
                      for r in tables["HERO_EQUIPMENT"]["values"]
                      if r["heroGroupId"] in native_groups and (r["equipRank"] == 0 or r["autoLevelUp"] == 1)}
    return {"sourceVersion": "12.4.1", "bundleSha256": bundle_sha256, "sourceAssets": sorted(TABLES),
            "awakeningLevel": tables["GAME_CONFIG"]["POTENTIAL_AWAKENING_LV"],
            "awakeSkillCap": tables["GAME_CONFIG"]["SKILL_PREVIEW_AWAKEN_SKILLLV"],
            "awakeningPaths": paths, "awakeningPrices": awaken, "awakenedSkillPrices": skills,
            "nativeRanks": ranks, "nativeMasteries": mastery, "nativeAutomaticEquipment": auto_equipment,
            "nativeFragmentExperience": {r["heroId"]: r["heroTierExp"] for r in native if r["heroTierExp"] > 0},
            "nativeMaterials": unique((r for r in tables["LEVELUP_MATERIAL_EXP"]["values"] if r["materialExp"] > 0),
                                      lambda r: f"{r['growType']}:{r['materialId']}", lambda r: r["materialExp"]),
            "itemTypes": {i: item_types[i] for i in sorted({r["mapId"] for r in ranks.values() if r["mapId"] in item_types}
                           | {r["materialId"] for r in tables["LEVELUP_MATERIAL_EXP"]["values"] if r["materialExp"] > 0})}}


def extract(bundle: Path, output: Path):
    import UnityPy
    tables = {}
    for obj in UnityPy.load(str(bundle)).objects:
        if obj.type.name != "MonoBehaviour":
            continue
        data = obj.read_typetree()
        name = data.get("m_Name")
        if name in TABLES:
            if name in tables:
                raise ValueError(f"Duplicate table {name}")
            tables[name] = data
    if missing := TABLES - tables.keys():
        raise ValueError(f"Missing tables {sorted(missing)}")
    result = build(tables, hashlib.sha256(bundle.read_bytes()).hexdigest())
    output.parent.mkdir(parents=True, exist_ok=True)
    temp = output.with_suffix(".tmp")
    temp.write_text(json.dumps(result, separators=(",", ":")) + "\n", encoding="utf-8")
    temp.replace(output)
    print({k: len(v) for k, v in result.items() if isinstance(v, dict)})


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    extract(args.bundle, args.output)
