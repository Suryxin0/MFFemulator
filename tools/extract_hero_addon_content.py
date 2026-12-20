"""Extract current elite-gear unlock, upgrade, and allocation rules."""

import argparse
import hashlib
import json
from pathlib import Path


TABLES = {"HERO_ADDON", "ADDON_LV_GRADE", "ADDON_STAT", "ADDON_SKILL", "HERO_LIST",
          "HERO_SKILL", "ITEM", "GAME_CONFIG"}


def build(tables, bundle_sha256):
    config = tables["GAME_CONFIG"]
    required_tier = config["ADDON_REQ_TIER"]
    point_limit = config["ADDON_RANKUP_RATE_POINT_MAX"]
    eligible = {row["groupId"] for row in tables["HERO_LIST"]["values"]
                if row["tier"] == required_tier and row["isVisible"] == 1}
    items = {row["itemID"]: row["itemType"] for row in tables["ITEM"]["values"]}

    def index(name, field):
        rows = tables[name]["values"]
        result = {row[field]: row for row in rows}
        if len(result) != len(rows):
            raise ValueError(f"Duplicate {name} key")
        return result

    def price(row):
        materials = []
        for item, amount in zip(row["MaterialIds"], row["MaterialQtys"], strict=True):
            if item == amount == 0:
                continue
            if item not in items or amount <= 0:
                raise ValueError(f"Invalid elite-gear ingredient: {item} × {amount}")
            materials.append({"id": item, "type": items[item], "quantity": amount})
        if row["CostGold"] < 0:
            raise ValueError("Invalid elite-gear gold price")
        return {"coin": row["CostGold"], "materials": materials}

    skill_groups = {key: row["SkillGroupIds"] for key, row in index("ADDON_SKILL", "AddOnSkillGroupId").items()}
    if any(not skills or min(skills) <= 0 or len(set(skills)) != len(skills) for skills in skill_groups.values()):
        raise ValueError("Invalid elite-gear skill group")
    skill_ids = {skill for group in skill_groups.values() for skill in group}
    skill_caps = {}
    for row in tables["HERO_SKILL"]["values"]:
        skill = row["skillGroupId"]
        if skill in skill_ids:
            skill_caps[skill] = max(skill_caps.get(skill, 0), row["skillLevel"])
    if set(skill_caps) != skill_ids or any(level <= 0 for level in skill_caps.values()):
        raise ValueError("Missing elite-gear skill level rules")
    stats = {key: row["MaxLevelLimit"] for key, row in index("ADDON_STAT", "AbilityId").items()}
    if any(key <= 0 or value <= 0 for key, value in stats.items()):
        raise ValueError("Invalid elite-gear stat cap")
    groups = {}
    for key, row in index("HERO_ADDON", "HeroGroupId").items():
        skill_group = row["AddOnSkillGroupId"]
        if key not in eligible or skill_group not in skill_groups:
            raise ValueError(f"Unknown elite-gear hero or skill group: {key}")
        groups[key] = {"skillGroup": skill_group, "price": price(row)}

    levels = {}
    for key, row in index("ADDON_LV_GRADE", "Level").items():
        rank_up = row["UpgradeType"] == 2
        rates, points = row["PointRates"], row["PointQtys"]
        if row["UpgradeType"] not in (1, 2) or row["EarnStatPoint"] < 0 or row["EarnSkillPoint"] < 0:
            raise ValueError(f"Invalid elite-gear level: {key}")
        outcomes = []
        if rank_up:
            if sum(rates) != point_limit or any(weight <= 0 for weight in rates) or any(point <= 0 for point in points):
                raise ValueError(f"Invalid elite-gear breakthrough probabilities: {key}")
            outcomes = [{"successType": i, "weight": weight, "points": point}
                        for i, (weight, point) in enumerate(zip(rates, points, strict=True), 1)]
        elif any(rates) or any(points):
            raise ValueError(f"Normal elite-gear level has breakthrough outcomes: {key}")
        levels[key] = {"price": price(row), "statPoints": row["EarnStatPoint"], "skillPoints": row["EarnSkillPoint"],
                       "outcomes": outcomes}
    if not levels or sorted(levels) != list(range(1, max(levels) + 1)):
        raise ValueError("Incomplete elite-gear leveling rules")
    return {"sourceVersion": "12.4.1", "bundleSha256": bundle_sha256, "requiredTier": required_tier,
            "pointLimit": point_limit, "statResetPrice": config["ADDON_STAT_RESET_COST"],
            "skillResetPrice": config["ADDON_SKILL_RESET_COST"], "groups": groups, "levels": levels,
            "stats": stats, "skillGroups": skill_groups, "skillCaps": skill_caps}


def extract(bundle: Path, output: Path):
    import UnityPy

    tables = {}
    for asset in UnityPy.load(str(bundle)).objects:
        if asset.type.name != "MonoBehaviour" or (name := asset.peek_name()) not in TABLES:
            continue
        if name in tables:
            raise ValueError(f"Duplicate elite-gear table {name}")
        tables[name] = asset.read_typetree()
    if missing := TABLES - tables.keys():
        raise ValueError(f"Missing elite-gear tables: {sorted(missing)}")
    data = build(tables, hashlib.sha256(bundle.read_bytes()).hexdigest())
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(data, separators=(",", ":")) + "\n", encoding="utf-8")
    print({key: len(value) for key, value in data.items() if isinstance(value, dict)})


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    extract(args.bundle, args.output)
