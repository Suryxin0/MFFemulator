"""Extract ordinary hero equipment from the target bundle, not old row counts."""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path


def build(tables: dict, digest: str) -> dict:
    rows = tables["HERO_EQUIPMENT"]["values"]
    items = {r["itemID"]: r for r in tables["ITEM"]["values"]}
    keyed = {(r["heroGroupId"], r["equipType"], r["equipRank"]): r for r in rows}
    if len(keyed) != len(rows) or len({r["id"] for r in rows}) != len(rows):
        raise ValueError("Duplicate equipment identity")
    equipment, transitions, points, options = {}, {}, {}, {}
    for r in sorted(rows, key=lambda x: x["id"]):
        equipment[str(r["id"])] = {
            "id": r["id"], "group": r["heroGroupId"], "slot": r["equipType"],
            "rank": r["equipRank"], "level": r["equipLevel"],
            "optionGroup": r["optionGroup"], "optionChangePrice": r["optionChangePrice"],
            "unlockUruSlot": r["unlockURUSlot"],
        }
        if r["equipRank"] == 0:
            continue
        before = keyed.get((r["heroGroupId"], r["equipType"], r["equipRank"] - 1))
        if before is None:
            raise ValueError(f"Missing predecessor of equipment {r['id']}")
        materials = []
        for m in r["listMaterial"]:
            item = items[m["itemId"]]
            materials.append({"id": m["itemId"], "type": item["itemType"], "quantity": m["quantity"]})
        mode = "automatic" if r["autoLevelUp"] else "random" if r["equipRank"] >= tables["GAME_CONFIG"]["ActiveEnchantPointMinRank"] else "deterministic"
        transitions[str(before["id"])] = {
            "target": r["id"], "mode": mode, "coin": r["rankUpPrice"],
            "cash": r["rankUpCashPrice"], "materials": materials,
            "pointKey": f"{r['equipType']}:{r['equipRank']}" if mode == "random" else None,
        }
    for r in tables["HERO_EQUIPMENT_POINT"]["list"]:
        outcomes = [{"weight": r[f"pointRate{i}"], "points": r[f"pointQty{i}"]} for i in range(1, 4)]
        if sum(x["weight"] for x in outcomes) != r["rankUpRateMax"] or min(x["points"] for x in outcomes) <= 0:
            raise ValueError("Invalid equipment point distribution")
        points[f"{r['equipType']}:{r['equipRank']}"] = {"maximum": r["rankUpRateMax"], "outcomes": outcomes}
    groups = {r["optionGroup"] for r in rows} - {0}
    for r in tables["RANDOM_OPTION"]["values"]:
        group = r["id"] // 100 * 100
        if group in groups:
            options.setdefault(str(group), []).append({"type": r["type"], "minimum": r["min"],
                                                      "maximum": r["max"], "weight": r["prob"]})
    if set(map(int, options)) != groups or any(sum(x["weight"] for x in v) != 10000 for v in options.values()):
        raise ValueError("Incomplete equipment option distribution")
    for source, edge in transitions.items():
        if edge["mode"] == "random" and edge["pointKey"] not in points:
            raise ValueError(f"Missing point distribution for {source}")
    return {"sourceVersion": "12.4.1", "bundleSha256": digest,
            "optionBatchCount": tables["GAME_CONFIG"]["EquipOptionConsecutiveChangeCount"],
            "sourceAssets": ["HERO_EQUIPMENT", "HERO_EQUIPMENT_POINT", "RANDOM_OPTION", "ITEM", "GAME_CONFIG"],
            "mechanismReference": "openmff ordinary/auto equipment transactions; values re-extracted",
            "equipment": equipment, "transitions": transitions, "points": points, "options": options}


def extract(bundle: Path, output: Path) -> dict:
    import UnityPy
    wanted = {"HERO_EQUIPMENT", "HERO_EQUIPMENT_POINT", "RANDOM_OPTION", "ITEM", "GAME_CONFIG"}
    tables = {}
    for obj in UnityPy.load(str(bundle)).objects:
        if obj.type.name != "MonoBehaviour":
            continue
        tree = obj.read_typetree()
        if tree.get("m_Name") in wanted:
            if tree["m_Name"] in tables:
                raise ValueError("Duplicate table")
            tables[tree["m_Name"]] = tree
    if set(tables) != wanted:
        raise ValueError("Missing current equipment tables")
    value = build(tables, hashlib.sha256(bundle.read_bytes()).hexdigest())
    output.parent.mkdir(parents=True, exist_ok=True)
    temporary = output.with_name(output.name + ".tmp")
    temporary.write_text(json.dumps(value, ensure_ascii=False, separators=(",", ":")) + "\n", encoding="utf-8")
    temporary.replace(output)
    return value


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    value = extract(args.bundle, args.output)
    print(json.dumps({"sha256": value["bundleSha256"], **{k: len(value[k]) for k in ("equipment", "transitions", "points", "options")}}))
