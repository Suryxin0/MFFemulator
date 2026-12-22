"""Extract hero type progression and documented unlock dependencies from 12.4.1."""
import argparse
import hashlib
import json
from pathlib import Path


def material_recipes(table: dict, items: dict) -> list[dict]:
    recipes = []
    seen = set()
    for row in table["values"]:
        source = items[row["materialId"]]
        result = items[row["resultId"]]
        mode, category = row["type"], row["category"]
        key = mode, row["materialId"]
        if (key in seen or mode not in (1, 2) or row["priceType"] != 2 or row["priceValue"] < 0 or
                source["itemType"] != result["itemType"] or result["maxStackCount"] <= 1 or
                row["materialValue"] < 1 or row["resultValue"] < 1 or
                (mode == 1 and (result["grade"] != source["grade"] + 1 or row["resultValue"] != 1)) or
                (mode == 2 and (result["grade"] != 1 or source["grade"] <= 1 or row["materialValue"] != 1))):
            raise ValueError(f"Unsupported material conversion rule {row['id']}")
        seen.add(key)
        recipes.append({"mode": mode, "category": category, "materialId": row["materialId"],
                        "required": row["materialValue"], "itemType": source["itemType"],
                        "resultId": row["resultId"], "quantity": row["resultValue"],
                        "maxStack": result["maxStackCount"], "gold": row["priceValue"]})
    return recipes


def build(tables: dict, digest: str) -> dict:
    items = {r["itemID"]: r for r in tables["ITEM"]["values"]}
    rules = {}
    for row in tables["ATTRIBUTE_ENCHANT"]["values"]:
        material = [r for r in row["requireItemList"] if r.get("type")]
        if len(material) != 1 or material[0]["type"] != 100:
            raise ValueError("Unsupported hero type material shape")
        item = items[material[0]["value"]]
        key = f"{row['groupId']}:{row['grade']}"
        if key in rules or not 0 <= row["prob"] <= 1000000:
            raise ValueError("Invalid hero type rule")
        rules[key] = {"coin": row["price"], "probability": row["prob"],
                      "materialId": item["itemID"], "materialType": item["itemType"],
                      "quantity": material[0]["qty"]}
    groups = {int(key.split(':')[0]) for key in rules}
    heroes = {str(r["heroId"]): r["synastryGroupId"] for r in tables["HERO_LIST"]["values"]
              if r["isVisible"] == 1 and r["synastryGroupId"] in groups}
    config = tables["GAME_CONFIG"]
    unlocks = {key: config[key] for key in ["UNLOCK_TYPEKIT_STAGE", "UNLOCK_ISO8_STAGE", "UNLOCK_URU_STAGE",
        "UNLOCK_PRIVATE_STAGE", "UNLOCK_SPECIAL_GEAR_STAGE", "ATTR_ENCHANT_UNLOCK_LEVEL", "ATTR_ENCHANT_UNLOCK_POTENTIAL"]}
    return {"sourceVersion": "12.4.1", "bundleSha256": digest,
            "sourceAssets": ["ATTRIBUTE_ENCHANT", "HERO_LIST", "ITEM", "GAME_CONFIG", "CONVERT"],
            "unlockConditions": unlocks, "heroes": heroes, "rules": rules,
            "tickets": {str(r["itemID"]): r["useValue"] for r in items.values() if r["itemType"] == 321},
            "materialRecipeRevision": 1, "materialRecipes": material_recipes(tables["CONVERT"], items)}


def extract(bundle: Path, output: Path):
    import UnityPy
    names = {"ATTRIBUTE_ENCHANT", "HERO_LIST", "ITEM", "GAME_CONFIG", "CONVERT"}
    tables = {}
    for obj in UnityPy.load(str(bundle)).objects:
        if obj.type.name != "MonoBehaviour": continue
        tree = obj.read_typetree()
        if tree.get("m_Name") in names: tables[tree["m_Name"]] = tree
    if set(tables) != names: raise ValueError("Missing current type-enhancement table")
    value = build(tables, hashlib.sha256(bundle.read_bytes()).hexdigest())
    output.parent.mkdir(parents=True, exist_ok=True)
    temporary = output.with_name(output.name + ".tmp")
    temporary.write_text(json.dumps(value, ensure_ascii=False, separators=(",", ":")) + "\n", encoding="utf-8")
    temporary.replace(output)
    return value


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--bundle", type=Path, required=True)
    p.add_argument("--output", type=Path, required=True)
    a = p.parse_args(); value = extract(a.bundle, a.output)
    print(json.dumps({"unlocks": value["unlockConditions"],
                      **{k: len(value[k]) for k in ["heroes", "rules", "tickets", "materialRecipes"]}}))
