"""Select ordinary starter skill transitions from the reused current HERO_SKILL catalog."""

import argparse
import copy
import hashlib
import json
from pathlib import Path


def extract(catalog: Path, capture: Path, starter: Path, common: Path, output: Path, fixture: Path,
            hero_growth: Path | None = None) -> None:
    source = json.loads(catalog.read_bytes())
    characters = json.loads(starter.read_bytes())["characters"]
    groups = {skill // 100 for hero in characters for skill in json.loads(hero["detailsJson"])["skill"]}
    if hero_growth is not None:
        growth = json.loads(hero_growth.read_bytes())
        groups.update(skill // 100 for hero in growth["ranks"].values() for skill in hero["skillIds"])
    transitions = {}
    omitted_materials = 0
    for key, row in source["transitions"].items():
        if row["skill_group_id"] not in groups:
            continue
        if row["material_id"] != 0 and row["material_qty"] != 0:
            omitted_materials += 1
            continue
        transitions[key] = {"before": row["from_skill"], "after": row["to_skill"],
                            "heroGroupId": row["hero_group_id"], "coinCost": row["coin_cost"],
                            "requiredHeroLevel": row["required_hero_level"]}
    raw = capture.read_bytes()
    wire = json.loads(raw)
    if wire["request"]["plaintext"].split("?", 1)[0] != "EnhanceSkill" or wire["response"]["codec"] != "plain":
        raise ValueError("Expected a decoded plain EnhanceSkill capture")
    desc = json.loads(wire["response"]["plaintext"])["desc"]
    neutral = json.loads(common.read_bytes())["response"]["desc"]
    shape = {key: copy.deepcopy(neutral[key]) for key in desc if key not in {"skill", "coin", "ugi"}}
    digest = hashlib.sha256(raw).hexdigest()
    result = {"sourceVersion": "12.4.1", "wireShapeVersion": "12.2.0",
              "bundleSha256": source["source"]["sha256"], "wireShapeSha256": digest,
              "scope": "ordinary no-material upgrades for selected current hero groups; advanced material upgrades pending",
              "omittedMaterialTransitions": omitted_materials,
              "response": {"err": 0, "now": 0, "desc": shape}, "transitions": transitions}
    checks = {"sourceSha256": digest, "operation": "EnhanceSkill", "responseCodec": "plain",
              "responseFieldNames": list(desc), "anchor": {"heroId": 1061000126, "heroGroupId": 1,
                  "before": 100013501, "after": 100013502, "coinCost": 50000}}
    for path, value in [(output, result), (fixture, checks)]:
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ["catalog", "capture", "starter", "common", "output", "fixture"]:
        parser.add_argument("--" + name, type=Path, required=True)
    parser.add_argument("--hero-growth", type=Path)
    args = parser.parse_args()
    extract(args.catalog, args.capture, args.starter, args.common, args.output, args.fixture, args.hero_growth)
