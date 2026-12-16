"""Extract the compact HERO_SKILL upgrade catalog from the Unity text bundle.

The source bundle is opened read-only.  The generated JSON contains only the
fields the local account server needs to validate and price skill upgrades.
"""

from __future__ import annotations

import argparse
import base64
import hashlib
import json
from collections import defaultdict
from pathlib import Path


# Migrated from openmff/work/extract_skill_catalog.py; see E23 provenance.
import UnityPy  # noqa: E402


SCHEMA_VERSION = 1
EXPECTED_ANCHORS = {
    (100013501, 100013502): 50_000,
    (100013502, 100013503): 130_000,
    (100013503, 100013504): 209_000,
}


def transition_key(before: int, after: int) -> str:
    raw = f"{before}-{after}".encode("ascii")
    return base64.b64encode(raw).decode("ascii")


def read_hero_skill_tree(bundle_path: Path) -> dict:
    environment = UnityPy.load(str(bundle_path))
    matches: list[dict] = []
    for obj in environment.objects:
        if obj.type.name != "MonoBehaviour":
            continue
        try:
            tree = obj.read_typetree()
        except Exception:
            continue
        if tree.get("m_Name") == "HERO_SKILL":
            matches.append(tree)
    if len(matches) != 1:
        raise ValueError(f"expected one HERO_SKILL object, found {len(matches)}")
    return matches[0]


def build_catalog(tree: dict, source_path: Path) -> dict:
    keys = tree.get("keys")
    values = tree.get("values")
    if not isinstance(keys, list) or not isinstance(values, list) or len(keys) != len(values):
        raise ValueError("HERO_SKILL keys/values are missing or have different lengths")

    groups: dict[int, list[dict]] = defaultdict(list)
    for key, value in zip(keys, values, strict=True):
        if not isinstance(value, dict):
            raise ValueError("HERO_SKILL contains a non-object value")
        skill_id = int(value["skillId"])
        if int(key) != skill_id:
            raise ValueError(f"HERO_SKILL key mismatch for skill {skill_id}")
        groups[int(value["skillGroupId"])].append(value)

    transitions: dict[str, dict] = {}
    ambiguous_groups: list[int] = []
    for group_id, records in groups.items():
        by_level: dict[int, list[dict]] = defaultdict(list)
        for record in records:
            by_level[int(record["skillLevel"])].append(record)
        if any(len(level_records) != 1 for level_records in by_level.values()):
            ambiguous_groups.append(group_id)
            continue
        ordered = [by_level[level][0] for level in sorted(by_level)]
        for before, after in zip(ordered, ordered[1:]):
            from_level = int(before["skillLevel"])
            to_level = int(after["skillLevel"])
            if to_level != from_level + 1:
                continue
            before_id = int(before["skillId"])
            after_id = int(after["skillId"])
            key = transition_key(before_id, after_id)
            if key in transitions:
                raise ValueError(f"duplicate transition key: {key}")
            transitions[key] = {
                "from_skill": before_id,
                "to_skill": after_id,
                "skill_group_id": group_id,
                "hero_group_id": int(after["heroGroupId"]),
                "from_level": from_level,
                "to_level": to_level,
                "coin_cost": int(after["levelUpGold"]),
                "required_hero_level": int(after["levelUpRequiredLevel"]),
                "material_id": int(after.get("skillLevelUpMaterialId_1", 0)),
                "material_qty": int(after.get("skillLevelUpMaterialQty_1", 0)),
            }

    catalog = {
        "schema_version": SCHEMA_VERSION,
        "source": {
            "asset": tree.get("m_Name"),
            "sha256": hashlib.sha256(source_path.read_bytes()).hexdigest(),
        },
        "record_count": len(values),
        "group_count": len(groups),
        "transition_count": len(transitions),
        "ambiguous_group_count": len(ambiguous_groups),
        "ambiguous_groups": sorted(ambiguous_groups),
        "transitions": transitions,
    }
    validate_anchors(catalog)
    return catalog


def validate_anchors(catalog: dict) -> None:
    transitions = catalog["transitions"]
    for (before, after), expected_cost in EXPECTED_ANCHORS.items():
        key = transition_key(before, after)
        actual = transitions.get(key)
        if actual is None:
            raise ValueError(f"missing captured anchor transition {before}->{after}")
        if actual["coin_cost"] != expected_cost:
            raise ValueError(
                f"anchor cost mismatch for {before}->{after}: "
                f"expected {expected_cost}, got {actual['coin_cost']}"
            )


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("bundle", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()

    tree = read_hero_skill_tree(args.bundle)
    catalog = build_catalog(tree, args.bundle)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(
        json.dumps(catalog, ensure_ascii=False, separators=(",", ":")),
        encoding="utf-8",
    )
    print(
        "extracted "
        f"{catalog['record_count']} records, "
        f"{catalog['group_count']} groups, "
        f"{catalog['transition_count']} transitions, "
        f"{catalog['ambiguous_group_count']} ambiguous groups"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
