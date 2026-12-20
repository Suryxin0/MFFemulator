"""Prepare a local Timeline opponent catalog from the historical catalog."""

import argparse
import gzip
import hashlib
import json
from pathlib import Path
import re
import tempfile


FIRST_OFFLINE_ID = 2_100_000_000
NUMERIC_TEXT = re.compile(r"[0-9,\-]*")
HERO_SLOTS = ("hero1", "hero2", "hero3")


def load(path):
    data = path.read_bytes()
    if path.suffix == ".gz":
        data = gzip.decompress(data)
    return json.loads(data)


def fields(source, numbers=(), texts=()):
    result = {}
    for key in numbers:
        if key in source:
            if type(source[key]) is not int:
                raise ValueError(f"Expected a numeric battle field: {key}")
            result[key] = source[key]
    for key in texts:
        if key in source:
            if not isinstance(source[key], str) or not NUMERIC_TEXT.fullmatch(source[key]):
                raise ValueError(f"Expected an encoded numeric battle field: {key}")
            result[key] = source[key]
    return result


def numbers(values):
    if not isinstance(values, list) or any(type(value) is not int for value in values):
        raise ValueError("Expected numeric battle entries")
    return values


def hero_snapshot(source, remap):
    hero = fields(source, ("id", "gid", "lv", "exp", "grade", "pg", "aLv", "attrLv", "cosID", "strikerSlot",
                           "mLv", "psp", "rpup", "bccnt", "addIsoDeckCount", "curIsoDeckNo"))
    hero["skill"] = numbers(source["skill"])
    hero["equipments"] = []
    for original in source["equipments"]:
        gear = fields(original, ("enLv", "ep", "gid", "id", "type"), ("opt",))
        gear["uru"] = [dict(fields(slot, ("id",)), amp=slot["amp"] is True) for slot in original.get("uru", [])]
        hero["equipments"].append(gear)
    hero["specialEquipContentInfo"] = [dict(fields(slot, ("slotNo",)), contentType=numbers(slot["contentType"]))
                                       for slot in source.get("specialEquipContentInfo", [])]
    hero["isoDeckList"] = [dict(fields(deck, ("no", "setID")),
                                slots=",".join(str(remap(int(serial or 0))) for serial in deck["slots"].split(",")))
                           for deck in source["isoDeckList"]]
    if "addon" in source:
        addon = source["addon"]
        hero["addon"] = dict(fields(addon, ("level", "enchantPoint")),
                             addonStat=[fields(row, ("id", "lv")) for row in addon["addonStat"]],
                             addonSkill=[fields(row, ("id", "lv")) for row in addon["addonSkill"]])
    return hero


def battle_snapshot(source):
    serials = {}

    def remap(serial):
        if type(serial) is not int or serial < 0:
            raise ValueError("Invalid battle equipment reference")
        return serials.setdefault(serial, len(serials) + 1) if serial else 0

    result = fields(source, ("leaderHeroID", "leaderHeroLv", "leaderHeroPg", "startIdx", "gLv"),
                    ("CBList", "buffList", "arenaHeroBonus"))
    for collection, numeric, encoded in (("cardData", ("quality",), ("opt", "awakenColor", "awakenOptionData", "bonusOptionData")),
                                          ("swordData", ("enchantLv",), ("opt",)), ("isoData", ("enLv",), ("opt",))):
        result[collection] = [dict(fields(row, ("id", *numeric), encoded), isn=remap(row["isn"]))
                              for row in source[collection]]
    for key in HERO_SLOTS:
        result[key] = hero_snapshot(source[key], remap)
    result["strikerHeroList"] = [hero_snapshot(hero, remap) for hero in source["strikerHeroList"]]
    result["cosList"] = [fields(row, ("gid", "cosGrade", "cosID", "cosExp", "cosGID", "equipYN"), ("cosOpts",))
                         for row in source["cosList"]]
    result["cosSynergyList"] = numbers(source["cosSynergyList"])
    result["cosReqID"] = {str(int(group)): numbers(costumes) for group, costumes in source["cosReqID"].items()}
    result["cRList"] = numbers(source["cRList"])
    result["emblemList"] = [fields(row, ("emblemID", "level")) for row in source.get("emblemList", [])]
    result["squadCollection"] = [dict(fields(row, ("squadID", "squadLevel", "squadSpecialOption")),
                                      optionList=numbers(row["optionList"])) for row in source["squadCollection"]]
    agent = source["aro"]
    result["aro"] = dict(fields(agent, ("agel", "aggl", "aggroup", "agge", "agee", "aggr", "aglv")),
                         agal=[fields(row, ("agsId", "agsLv")) for row in agent["agal"]])
    return result


def verify_battle_references(opponents, target_content, timeline):
    version = timeline["sourceVersion"]
    bundle_hash = timeline["bundleSha256"]

    def read_reference(name):
        document = load(target_content / name)
        if document["sourceVersion"] != version or document["bundleSha256"].lower() != bundle_hash.lower():
            raise ValueError(f"Mismatched target content: {name}")
        return document

    hero_forms = read_reference("higher-growth-content.json")["heroes"]
    hero_groups = read_reference("hero-growth-content.json")["summons"]
    character_equipment = read_reference("equipment-content.json")["equipment"]
    item_index = load(target_content / "item-index.json.gz")
    if item_index["client_version"] != version or item_index["source"]["bundle_sha256"].lower() != bundle_hash.lower():
        raise ValueError("The target item index uses a different client version or bundle")
    items = {item["item_id"] for item in item_index["items"]}
    transitions = read_reference("skill-content.json")["transitions"]
    skills = {entry[field] for entry in transitions.values() for field in ("before", "after")}
    for hero in hero_forms.values():
        skills.update(hero["skills"])

    for row in opponents:
        snapshot = row["snapshot"]
        for hero in [*(snapshot[key] for key in HERO_SLOTS), *snapshot["strikerHeroList"]]:
            if str(hero["id"]) not in hero_forms or str(hero["gid"]) not in hero_groups:
                raise ValueError("A battle hero is absent from the target client content")
            if any(skill and skill not in skills for skill in hero["skill"]):
                raise ValueError("A battle skill is absent from the target client content")
            for equipment in hero["equipments"]:
                item_id = equipment["id"]
                if equipment["type"] in {1, 2, 3, 4}:
                    known = str(item_id) in character_equipment
                else:
                    known = item_id in items
                if item_id and not known:
                    raise ValueError("A battle equipment reference is absent from the target client content")
        if any(item["id"] and item["id"] not in items for key in ("cardData", "swordData", "isoData") for item in snapshot[key]):
            raise ValueError("A battle item is absent from the target client content")


def export_opponents(source, target_content, source_client_version):
    source_bytes = source.read_bytes()
    catalog = json.loads(source_bytes)
    if catalog.get("schema_version") != 2 or catalog.get("catalog_kind") != "pvp_timeline_opponents":
        raise ValueError("Expected the historical version 2 Timeline opponent catalog")
    timeline = load(target_content / "timeline-content.json")
    target_leagues = {row["id"] for row in timeline["leagues"]}
    opponents = []
    for league_key, pool in sorted(catalog["pools"].items(), key=lambda row: int(row[0])):
        league = int(league_key)
        if league not in target_leagues or league != pool["league_id"]:
            raise ValueError("Opponent league is absent from the target client content")
        for order, row in enumerate(pool["entries"], 1):
            if row["rank"] != order or order >= 10_000:
                raise ValueError("Invalid historical opponent order")
            original = row["opponent"]
            points = original["arenaPoint"]
            if type(points) is not int or points < 0 or original["leagueID"] != league:
                raise ValueError("Invalid historical opponent rating")
            opponents.append({"id": FIRST_OFFLINE_ID + league * 10_000 + order, "leagueId": league,
                              "arenaPoint": points, "snapshot": battle_snapshot(original)})
    verify_battle_references(opponents, target_content, timeline)
    return {"schemaVersion": 1, "sourceClientVersion": source_client_version,
            "sourceCatalogSha256": hashlib.sha256(source_bytes).hexdigest(), "targetClientVersion": timeline["sourceVersion"],
            "targetBundleSha256": timeline["bundleSha256"], "opponents": opponents}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--source-client-version", required=True)
    parser.add_argument("--target-content", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    if args.source.resolve() == args.output.resolve():
        parser.error("The output must be separate from the historical catalog")
    catalog = export_opponents(args.source, args.target_content, args.source_client_version)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    handle = tempfile.NamedTemporaryFile(dir=args.output.parent, prefix="timeline-catalog-", suffix=".tmp", delete=False)
    temporary_path = Path(handle.name)
    try:
        with handle:
            handle.write((json.dumps(catalog, sort_keys=True, separators=(",", ":")) + "\n").encode("utf-8"))
        temporary_path.replace(args.output)
    finally:
        temporary_path.unlink(missing_ok=True)
    sizes = {league: sum(row["leagueId"] == league for row in catalog["opponents"])
             for league in sorted({row["leagueId"] for row in catalog["opponents"]})}
    print(f"Prepared {len(catalog['opponents'])} opponents: {sizes}")
