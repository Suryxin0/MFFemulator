"""Reuse openmff's summon seeds and mastery mapping with current client tables."""

import argparse
import copy
import hashlib
import json
from pathlib import Path


ISO_SET_BY_STATUS = {1: 1, 2: 1, 3: 2, 4: 2, 5: 7, 6: 7, 7: 5, 8: 5}
TABLES = {"HERO_LIST", "HERO_EQUIPMENT", "HERO_AWAKENING", "ITEM", "AGENT_LV_GROW",
          "AGENT_LV_GROW_EXP", "HERO_STATUS", "RANDOM_OPTION"}


def initial_hero(row, equipment):
    group = row["groupId"]
    seed = []
    for slot in range(1, 5):
        matches = [e for e in equipment if e["heroGroupId"] == group
                   and e["equipType"] == slot and e["equipRank"] == 0]
        if len(matches) != 1:
            raise ValueError(f"Initial equipment is not unique: {group}:{slot}")
        seed.append({"opt": "", "gid": group, "uru": [{"amp": False, "id": 0} for _ in range(5)],
                     "id": matches[0]["id"], "ep": 0, "type": slot, "enLv": 0})
    skills = []
    for skill in row["skillIds"]:
        if skill == 0:
            break
        skills.append(skill)
    # Same seed as openmff additional_hero_transaction.build_initial_additional_hero.
    return {"gid": group, "attrLv": 0, "strikerSlot": 0, "cosID": 0, "lv": 1, "aLv": 0,
            "specialEquipContentInfo": [], "psp": 0, "rpup": 0, "bcts": 2147483647,
            "equipments": seed, "mLv": row["limitLV"], "grade": row["grade"], "skill": skills,
            "pg": 0, "isoDeckList": [{"no": 1, "slots": "0,0,0,0,0,0,0,0",
                                    "setID": ISO_SET_BY_STATUS[row["statusId"]]}],
            "id": row["heroId"], "bccnt": 0, "addIsoDeckCount": 0, "exp": 0, "curIsoDeckNo": 1}


def build(tables: dict, source_hash: str) -> dict:
    items = {r["itemID"]: r for r in tables["ITEM"]["values"]}
    equipment = tables["HERO_EQUIPMENT"]["values"]
    growth = {f"{r['tier']}:{r['grade']}": r["growLv"] for r in tables["AGENT_LV_GROW"]["list"]}
    summons = {}
    ordinary_groups = set()
    for row in tables["HERO_LIST"]["values"]:
        if row["isVisible"] != 1 or row["uniformGroupId"] != 0 or row["grade"] != 1:
            continue
        group = row["groupId"]
        hero = initial_hero(row, equipment)
        material = items[row["heroMapId"]]
        if material["itemType"] != 100 or row["heroMapCount"] <= 0 or row["heroMapRefundCount"] < 0:
            raise ValueError(f"Unsupported summon material for group {group}")
        if str(group) in summons:
            raise ValueError(f"Duplicate summon group {group}")
        tier = row["tier"]
        if f"{tier}:1" not in growth:
            raise ValueError(f"Missing initial Agent EXP for summon group {group}")
        summons[str(group)] = {"hero": hero, "materialId": row["heroMapId"],
                               "materialType": material["itemType"], "quantity": row["heroMapCount"],
                               "refundQuantity": row["heroMapRefundCount"]}
        if tier == 1:
            ordinary_groups.add(group)
        else:
            summons[str(group)]["nativeTier"] = tier
    masteries = {}
    for row in tables["HERO_AWAKENING"]["values"]:
        group = row["heroGroupId"]
        if group not in ordinary_groups:
            continue
        material = items[row["awakeningItemId"]]
        masteries[f"{group}:{row['awakeningLevel']}"] = {
            "coinCost": row["cost"], "mapId": row["heroMapId"], "mapQuantity": row["heroMapCount"],
            "materialId": row["awakeningItemId"], "materialType": material["itemType"],
            "materialQuantity": row["awakeningItemCount"]}
    ranks = {}
    for row in tables["HERO_LIST"]["values"]:
        if row["groupId"] not in ordinary_groups or row["isVisible"] != 1 or row["tier"] != 1:
            continue
        ranks[str(row["heroId"])] = {"heroId": row["heroId"], "heroGroupId": row["groupId"],
            "uniformId": row["uniformGroupId"], "tier": row["tier"], "grade": row["grade"],
            "maximumLevel": row["limitLV"], "mapId": row["heroMapId"], "mapQuantity": row["heroMapCount"],
            "coinCost": row["evolvePrice"], "skillIds": [x for x in row["skillIds"] if x]}
    thresholds = {}
    status_ids = {row["statusId"] for row in tables["HERO_LIST"]["values"] if str(row["heroId"]) in ranks}
    for level in range(1, 60):
        values = [row for row in tables["HERO_STATUS"]["values"] if row["StatusID"] in status_ids
                  and row["_Grade"]["value"] in range(1, 7) and row["_Level"]["value"] == level]
        observed = {row["_Exp"]["value"] for row in values}
        if len(observed) != 1 or len(values) != len(status_ids) * 6 or min(observed) <= 0:
            raise ValueError(f"Inconsistent ordinary hero EXP at level {level}")
        thresholds[str(level)] = observed.pop()
    automatic = {str(row["id"]): {"id": row["id"], "heroGroupId": row["heroGroupId"],
        "slot": row["equipType"], "rank": row["equipRank"], "requiredLevel": row["equipLevel"],
        "optionGroup": row["optionGroup"]} for row in equipment if row["heroGroupId"] in ordinary_groups
        and (row["equipRank"] == 0 or row["autoLevelUp"] == 1)}
    option_groups = {row["optionGroup"] for row in automatic.values()} - {0}
    options = {str(group): [{"type": row["type"], "minimum": row["min"], "maximum": row["max"],
                            "probability": row["prob"]}
                           for row in tables["RANDOM_OPTION"]["values"]
                           if row["id"] // 100 * 100 == group] for group in sorted(option_groups)}
    if any(sum(row["probability"] for row in rows) != 10000 for rows in options.values()):
        raise ValueError("Incomplete automatic equipment option probabilities")
    return {"sourceVersion": "12.4.1", "bundleSha256": source_hash,
            "scope": "biometric summons for all native tiers; ordinary native-T1 EXP/rank/mastery and automatic equipment",
            "summons": dict(sorted(summons.items(), key=lambda entry: entry[1].get("nativeTier", 1))),
            "masteries": masteries, "ranks": ranks, "thresholds": thresholds,
            "chips": {str(row["itemID"]): row["useValue"] for row in items.values() if row["itemType"] == 302},
            "automaticEquipment": automatic, "options": options,
            "agentGrowth": growth,
            "agentLevels": [{"level": r["growLv"], "maximumExp": int(r["maxExp"])}
                            for r in tables["AGENT_LV_GROW_EXP"]["list"]]}


def extract(bundle: Path, output: Path, capture: Path, common: Path, shape_output: Path,
            mastery_capture: Path, rank_capture: Path, chip_capture: Path, starter_state: Path) -> None:
    import UnityPy
    tables = {}
    for obj in UnityPy.load(str(bundle)).objects:
        if obj.type.name == "MonoBehaviour":
            tree = obj.read_typetree()
            if tree.get("m_Name") in TABLES:
                if tree["m_Name"] in tables:
                    raise ValueError("Duplicate client table")
                tables[tree["m_Name"]] = tree
    if tables.keys() != TABLES:
        raise ValueError(f"Missing client tables: {TABLES - tables.keys()}")
    result = build(tables, hashlib.sha256(bundle.read_bytes()).hexdigest())
    starter = json.loads(starter_state.read_bytes())
    result["agentTemplate"] = starter["operations"]["Login"]["response"]["desc"]["aro"]
    result["agentTemplateVersion"] = "12.4.1"
    result["agentTemplateSha256"] = hashlib.sha256(starter_state.read_bytes()).hexdigest()
    wire = json.loads(capture.read_bytes())
    if not wire["request"]["plaintext"].startswith("UseItem?") or "itemType=100&" not in wire["request"]["plaintext"]:
        raise ValueError("Expected a biometric summon capture")
    desc = json.loads(wire["response"]["plaintext"])["desc"]
    neutral = json.loads(common.read_bytes())["response"]["desc"]
    owned = set(next(iter(result["summons"].values()))["hero"]) | {"itemQty", "isn", "ugi", "aro"}
    shape = {key: copy.deepcopy(neutral[key]) for key in desc if key not in owned}
    shapes = {"sourceSha256": hashlib.sha256(capture.read_bytes()).hexdigest(),
              "wireShapeVersion": "12.2.0", "summon": shape, "responseFieldNames": list(desc)}
    for operation, path, owned_fields in [
        ("AwakenHeroMulti", mastery_capture, {"mISN", "aISN", "aLv", "aQty", "id", "mQty", "coin", "ugi", "aro"}),
        ("EvolveHeroMulti", rank_capture, {"updateItems", "mLv", "grade", "skill", "id", "coin", "ugi", "aro"}),
        ("UseItem", chip_capture, {"item", "hero", "bonusEXPList", "ugi", "aro"})]:
        wire = json.loads(path.read_bytes())
        if wire["request"]["plaintext"].split("?", 1)[0] != operation or wire["response"]["codec"] != "plain":
            raise ValueError(f"Expected plain {operation} capture")
        desc = json.loads(wire["response"]["plaintext"])["desc"]
        name = "chip" if operation == "UseItem" else operation
        shapes[name] = {key: ([] if key == "availableStageUserLevelClearRewards" else copy.deepcopy(neutral[key]))
                        for key in desc if key not in owned_fields}
        shapes[name + "Fields"] = list(desc)
        shapes[name + "Sha256"] = hashlib.sha256(path.read_bytes()).hexdigest()
    for path, value in [(output, result), (shape_output, shapes)]:
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ["bundle", "output", "capture", "common", "shape-output", "mastery-capture", "rank-capture",
                 "chip-capture", "starter-state"]:
        parser.add_argument("--" + name, type=Path, required=True)
    args = parser.parse_args()
    extract(args.bundle, args.output, args.capture, args.common, args.shape_output,
            args.mastery_capture, args.rank_capture, args.chip_capture, args.starter_state)
