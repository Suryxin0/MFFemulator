"""Build the special-equipment rules from the target text bundle, not legacy pools."""
import argparse
import hashlib
import json
from decimal import Decimal
from pathlib import Path

from extract_artifact_content import keyed, multimap


TABLES = {"ITEM", "SPECIAL_GEAR", "RANDOM_OPTION", "GAME_CONFIG", "ITEM_MIX_SPECIAL",
          "SPECIAL_GEAR_AWAKEN", "ITEM_CONVERT"}


def build(tables, digest, version):
    catalog = keyed(tables["ITEM"])
    gear = keyed(tables["SPECIAL_GEAR"])
    config = tables["GAME_CONFIG"]
    item_ids = {i for i, r in catalog.items() if r["itemType"] == 7}
    if set(gear) != item_ids or any(catalog[i]["maxStackCount"] != 1 for i in item_ids):
        raise ValueError("SPECIAL_GEAR and ITEM disagree")
    items = {
        i: dict(id=i, grade=catalog[i]["grade"], group=catalog[i]["itemGroup"], sell=catalog[i]["sellPrice"],
                options=r["options"], innateSkill=r["skillid"])
        for i, r in sorted(gear.items())
    }
    wanted = {s["groupId"] for r in items.values() for s in r["options"] if s["groupId"]}
    groups = multimap(tables["RANDOM_OPTION"], wanted)
    if groups.keys() != wanted or any(sum(r["prob"] for r in rows) != 10_000 for rows in groups.values()):
        raise ValueError("missing or invalid special equipment option pool")
    options = {i: [dict(ability=r["type"], skill=r["skillId"], min=r["min"], max=r["max"], weight=r["prob"])
                   for r in rows] for i, rows in sorted(groups.items())}
    rules = [dict(type=r["itemType"], grade=r["grade"], maxPoint=r["maxPoint"], materialPoint=r["materialPoint"],
                  enhanceCoin=r["enhancePrice"], rerollType=r["optionChangeItemType"], rerollQty=r["optionChangeItemQty"],
                  premium=r["optionChangePremiumYN"] != 0, rerollCoin=r["optionChangeCost"], unequip=r["unequipPrice"])
             for r in tables["ITEM_MIX_SPECIAL"]["values"]]
    awaken = {r["awakenMaterialQty"]: dict(first=r["awakenPrice"], repeat=r["reawakenPrice"],
                                           chance=round(Decimal(str(r["awakenJackpotProb"])) * 10000))
              for r in tables["SPECIAL_GEAR_AWAKEN"]["values"]}
    convert = {r["convertItemGrade"]: dict(cost=r["convertCost"], id=r["resultItemId"], qty=r["resultItemQty"])
               for r in tables["ITEM_CONVERT"]["values"] if r["convertItemType"] == 7}
    return dict(schemaVersion=2, sourceVersion=version, bundleSha256=digest, items=items, options=options,
                rules=rules, awaken=awaken, convert=convert, ordinaryGroup=config["SPECIAL_GEAR_OBELISK_GROUP"],
                maxOrdinaryGrade=config["EquipSpecialMaxEnhanceLevel"],
                coreItem=config["SPECIAL_GEAR_AWAKEN_MATERIAL_ID"], confirmationMax=config["CTP_AWAKEN_CONFIRMATION_MAX"],
                secondSlotCost=config["SPECIAL_GEAR_SLOT_COST"], tabStage=config["UNLOCK_SPECIAL_GEAR_STAGE"],
                ticketExcluded=[int(x) for x in config["CTP_EXCHANGE_TICKET_RESULT_EXCLUDE_ITEM"].split(",")],
                materials={i: r["grade"] for i, r in sorted(catalog.items()) if r["itemType"] == 9},
                materialSell={r["grade"]: r["sellPrice"] for r in catalog.values() if r["itemType"] == 9},
                tickets={i: r["itemType"] for i, r in sorted(catalog.items()) if r["itemType"] in {347, 348, 349}})


def main():
    import UnityPy

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundle", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--version", required=True)
    args = parser.parse_args()
    tables = {}
    for asset in UnityPy.load(str(args.bundle)).objects:
        if asset.type.name != "MonoBehaviour":
            continue
        table = asset.read_typetree()
        name = table.get("m_Name")
        if name in TABLES:
            if name in tables:
                raise ValueError(f"duplicate table: {name}")
            tables[name] = table
    if tables.keys() != TABLES:
        raise ValueError(f"missing tables: {TABLES - tables.keys()}")
    payload = build(tables, hashlib.sha256(args.bundle.read_bytes()).hexdigest(), args.version)
    args.output.write_bytes((json.dumps(payload, separators=(",", ":")) + "\n").encode("utf-8"))


if __name__ == "__main__":
    main()
