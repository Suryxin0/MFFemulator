"""Extract ISO-8 rules from the 12.4.1 text bundle into a deterministic runtime catalog."""

from __future__ import annotations

import argparse
import base64
import csv
import hashlib
import io
import json
from pathlib import Path
from tempfile import NamedTemporaryFile


MONO_TABLES = {
    "GAME_CONFIG",
    "ISO8_ENCHANT_ABILITY",
    "ISO8_ENCHANT_EXP",
    "ISO8_ENCHANT_LEVEL",
    "ISO8_SET_BUFF",
    "ISO8_SET_CHANGE",
    "ITEM",
    "ITEM_CONVERT",
    "ITEM_MIX",
    "RANDOM_OPTION",
}
TEXT_TABLES = {"ISO8_SET", "ISO8_SLOT_UNLOCK"}
ISO8_TYPES = set(range(200, 208))
SUPPORT_TYPES = {304, 319, 340}


def _rows(tree: dict) -> list[dict]:
    value = tree.get("list") if isinstance(tree.get("list"), list) else tree.get("values")
    if not isinstance(value, list) or not all(isinstance(row, dict) for row in value):
        raise ValueError(f"invalid table rows: {tree.get('m_Name')}")
    return value


def _multimap(tree: dict) -> dict[int, list[dict]]:
    keys, counts, values = tree.get("keys"), tree.get("counts"), tree.get("values")
    if not all(isinstance(value, list) for value in (keys, counts, values)):
        raise ValueError(f"invalid multimap: {tree.get('m_Name')}")
    if len(keys) != len(counts) or len(set(keys)) != len(keys) or any(n < 0 for n in counts) or sum(counts) != len(values):
        raise ValueError(f"invalid multimap lengths: {tree.get('m_Name')}")
    result: dict[int, list[dict]] = {}
    offset = 0
    for key, count in zip(keys, counts, strict=True):
        result[int(key)] = values[offset : offset + count]
        offset += count
    return result


def _decode_text_asset(value: object) -> str:
    if isinstance(value, bytes):
        value = value.decode("ascii")
    if not isinstance(value, str):
        raise ValueError("invalid ISO-8 text asset")
    raw = base64.b64decode(value, validate=True)
    return raw.decode("utf-16-le")


def _tsv(text: str) -> list[dict[str, int]]:
    reader = csv.DictReader(io.StringIO(text), delimiter="\t")
    rows = []
    for raw in reader:
        rows.append({key: int(value) for key, value in raw.items()})
    return rows


def _load(bundle: Path) -> tuple[dict[str, dict], dict[str, str]]:
    import UnityPy

    mono: dict[str, dict] = {}
    text: dict[str, str] = {}
    for obj in UnityPy.load(str(bundle)).objects:
        if obj.type.name == "MonoBehaviour":
            try:
                tree = obj.read_typetree()
            except Exception:
                continue
            name = tree.get("m_Name")
            if name in MONO_TABLES:
                if name in mono:
                    raise ValueError(f"duplicate table: {name}")
                mono[name] = tree
        elif obj.type.name == "TextAsset":
            asset = obj.read()
            name = getattr(asset, "m_Name", "")
            if name in TEXT_TABLES:
                if name in text:
                    raise ValueError(f"duplicate text table: {name}")
                text[name] = _decode_text_asset(getattr(asset, "m_Script", None))
    missing = (MONO_TABLES - mono.keys()) | (TEXT_TABLES - text.keys())
    if missing:
        raise ValueError(f"missing ISO-8 source tables: {sorted(missing)}")
    return mono, text


def _item(row: dict) -> dict:
    return {
        "item_id": int(row["itemID"]),
        "item_type": int(row["itemType"]),
        "grade": int(row["grade"]),
        "max_stack": int(row["maxStackCount"]),
        "sell_price": int(row["sellPrice"]),
        "use_value": int(row["useValue"]),
        "option_groups": [
            int(value) for value in (row.get("option1", 0), row.get("option2", 0))
            if int(value) != 0
        ],
    }


def build(bundle: Path) -> dict:
    mono, text = _load(bundle)
    return project(mono, text, hashlib.sha256(bundle.read_bytes()).hexdigest().upper())


def project(mono: dict, text: dict, source_hash: str) -> dict:
    item_rows = [row for row in _rows(mono["ITEM"]) if row.get("itemType") in ISO8_TYPES | SUPPORT_TYPES]
    items = {
        str(row["itemID"]): _item(row)
        for row in item_rows
    }
    if len(items) != len(item_rows):
        raise ValueError("Duplicate ISO-8 item definition")
    option_group_ids = {
        group_id for item in items.values() for group_id in item["option_groups"]
    }
    random_groups = _multimap(mono["RANDOM_OPTION"])
    random_options = {
        str(group_id): [
            {
                "id": int(row["id"]),
                "ability_id": int(row["type"]),
                "minimum": int(row["min"]),
                "maximum": int(row["max"]),
                "weight": int(row["prob"]),
            }
            for row in random_groups[group_id]
        ]
        for group_id in sorted(option_group_ids)
    }

    mix = {
        f"{row['type']}:{row['grade']}": {
            "item_type": int(row["type"]),
            "source_grade": int(row["grade"]),
            "price": int(row["price"]),
            "random_pick_id": int(row["randomPickId"]),
            "awaken_quantity": int(row["awakenqty"]),
        }
        for row in _rows(mono["ITEM_MIX"])
        if row.get("type") in ISO8_TYPES
    }
    convert = {
        f"{row['convertItemType']}:{row['convertItemGrade']}": {
            "item_type": int(row["convertItemType"]),
            "source_grade": int(row["convertItemGrade"]),
            "price": int(row["convertCost"]),
            "result_item_id": int(row["resultItemId"]),
            "result_quantity": int(row["resultItemQty"]),
        }
        for row in _rows(mono["ITEM_CONVERT"])
        if row.get("convertItemType") in ISO8_TYPES
    }

    set_rows = _tsv(text["ISO8_SET"])
    sets = {
        str(row["SET_ID"]): {
            "set_id": row["SET_ID"],
            "item_types": [row[f"SET_{index}"] for index in range(1, 9) if row[f"SET_{index}"]],
            "buff_group_id": row["BUFF_GROUP_ID"],
            "change_price": row["PRICE"],
            "change_id": row["CHANGE_ID"],
            "set_type": row["SET_TYPE"],
        }
        for row in set_rows
    }
    set_changes = {
        str(change_id): [
            {
                "set_id": int(row["setID"]),
                "weight": int(row["prob"]),
            }
            for row in rows
        ]
        for change_id, rows in sorted(_multimap(mono["ISO8_SET_CHANGE"]).items())
    }
    config = mono["GAME_CONFIG"]
    rules = {
        "big_success_factor": config["ISO8_BIG_SUCCESS_FACTOR"],
        "enchant_max_level": config["ISO8EnchantMax"],
        "maximum_grade": config["ISO8GradeMax"],
        "awaken_start_grade": config["ISO8BeginAwakenGrade"],
        "remove_prices": [config[f"ISO8_REMOVE_{grade}"] for grade in range(1, 13)],
        "option_change_price": config["ISO8_OPTION_CHANGE_PRICE"],
        "unlock_deck_prices": [config["UNLOCK_ISO8_GROUP_2"], config["UNLOCK_ISO8_GROUP_3"]],
        "maximum_batch_enchant": config["ISO8_MAX_BATCH_ENCHANT"],
        "maximum_batch_mix": config["ISO8_MAX_BATCH_MIX"],
        "batch_preserved_abilities": {
            "200:1": config["ISO8_WHITE_BATCH_MIX"],
            "201:1": config["ISO8_RED_BATCH_MIX"],
            "202:1": config["ISO8_BLUE_BATCH_MIX"],
            "203:1": config["ISO8_GREEN_BATCH_MIX"],
            "204:1": config["ISO8_ORANGE_BATCH_MIX"],
            "205:1": config["ISO8_YELLOW_BATCH_MIX"],
            "206:1": config["ISO8_VIOLET_BATCH_MIX"],
            "207:1": config["ISO8_BLACK_1_BATCH_MIX"],
            "207:2": config["ISO8_BLACK_2_BATCH_MIX"],
        },
        "public_option_groups": {
            "200:1": 1,
            "201:1": 2,
            "202:1": 3,
            "203:1": 4,
            "204:1": 5,
            "205:1": 6,
            "206:1": 7,
            "207:1": 8,
            "207:2": 9,
        },
        "option_probability_partition": {
            "category_type": 2,
            "category1": 10,
            "category2": 0,
        },
        "probability_scale": 1_000_000,
        "random_option_scale": 10_000,
    }
    slot_unlock = _tsv(text["ISO8_SLOT_UNLOCK"])
    return {
        "schema_version": 1,
        "catalog_kind": "iso8_current_client",
        "source": {
            "client_version": "12.4.1",
            "bundle_sha256": source_hash,
        },
        "counts": {
            "items": len(items),
            "random_option_groups": len(random_options),
            "random_option_rows": sum(map(len, random_options.values())),
            "sets": len(sets),
        },
        "rules": rules,
        "items": items,
        "random_options": random_options,
        "enchant_levels": _rows(mono["ISO8_ENCHANT_LEVEL"]),
        "enchant_exp": _rows(mono["ISO8_ENCHANT_EXP"]),
        "enchant_abilities": _rows(mono["ISO8_ENCHANT_ABILITY"]),
        "mix": mix,
        "convert": convert,
        "sets": sets,
        "set_changes": set_changes,
        "set_buffs": _rows(mono["ISO8_SET_BUFF"]),
        "slot_unlock_levels": [row["LEVEL"] for row in slot_unlock],
    }


def validate(catalog: dict) -> None:
    rules = catalog["rules"]
    ids = set(map(int, catalog["sets"]))
    if len(catalog["slot_unlock_levels"]) != 8:
        raise ValueError("ISO-8 slot count does not match the wire layout")
    stones: set[tuple[int, int]] = set()
    for item in catalog["items"].values():
        if item["item_type"] not in ISO8_TYPES:
            continue
        key = item["item_type"], item["grade"]
        if key in stones or item["max_stack"] != 1:
            raise ValueError(f"ISO-8 stone identity is ambiguous: {key}")
        stones.add(key)
    if stones != {(kind, grade) for kind in ISO8_TYPES for grade in range(1, rules["maximum_grade"] + 1)}:
        raise ValueError("Incomplete ISO-8 grade ladder")
    for group, rows in catalog["random_options"].items():
        if (sum(r["weight"] for r in rows) != rules["random_option_scale"]
                or len({r["ability_id"] for r in rows}) != len(rows)
                or any(r["weight"] <= 0 or not 0 <= r["minimum"] <= r["maximum"] for r in rows)):
            raise ValueError(f"Invalid ISO-8 option group: {group}")
    for row in catalog["sets"].values():
        changes = catalog["set_changes"].get(str(row["change_id"]), [])
        if (sum(r["weight"] for r in changes) != rules["probability_scale"]
                or any(r["set_id"] not in ids or r["weight"] <= 0 for r in changes)):
            raise ValueError(f"Invalid ISO-8 set distribution: {row['set_id']}")
    for table, field, count in (
        ("enchant_levels", "enchantLevel", rules["enchant_max_level"]),
        ("enchant_exp", "materialGrade", rules["maximum_grade"]),
    ):
        keys = [(row["grade"], row[field]) for row in catalog[table]]
        if len(keys) != len(set(keys)) or set(keys) != {
            (grade, target) for grade in range(1, rules["awaken_start_grade"] + 1) for target in range(1, count + 1)
        }:
            raise ValueError(f"Incomplete ISO-8 {table}")


def extract(bundle: Path, output: Path) -> dict:
    catalog = build(bundle)
    validate(catalog)
    value = (json.dumps(catalog, ensure_ascii=False, separators=(",", ":")) + "\n").encode("utf-8")
    output.parent.mkdir(parents=True, exist_ok=True)
    # Write bytes so independent Windows and Linux builds agree.
    with NamedTemporaryFile(dir=output.parent, delete=False) as stream:
        temporary = Path(stream.name)
        stream.write(value)
    try:
        temporary.replace(output)
    finally:
        temporary.unlink(missing_ok=True)
    return catalog


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(extract(args.bundle, args.output)["counts"], separators=(",", ":")))


if __name__ == "__main__":
    main()
