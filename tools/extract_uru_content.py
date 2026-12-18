"""Extract 12.4.1 Uru data. RANDOM_PICK provides candidates, not weights."""
import argparse
import hashlib
import json
import os
from pathlib import Path
from tempfile import NamedTemporaryFile

TABLES = {"ITEM", "GAME_CONFIG", "URU_LIST", "URU_AMP", "URU_AWAKEN_MATERIAL",
          "URU_PREMIUM", "URU_COMPOSE", "RANDOM_PICK"}
SCALE = 1_000_000


def unique(rows, key):
    output = {}
    for row in rows:
        k = key(row)
        if k in output:
            raise ValueError(f"duplicate Uru key: {k}")
        output[k] = row
    return output


def extract(bundle, output):
    import UnityPy

    tables = {}
    for obj in UnityPy.load(str(bundle)).objects:
        if obj.type.name != "MonoBehaviour":
            continue
        data = obj.read_typetree()
        name = data.get("m_Name")
        if name in TABLES:
            if name in tables:
                raise ValueError(f"duplicate asset {name}")
            tables[name] = data
    if tables.keys() != TABLES:
        raise ValueError(f"missing tables: {TABLES - tables.keys()}")

    raw_items = unique(tables["ITEM"]["values"], lambda row: row["itemID"])
    levels = unique(tables["URU_LIST"]["list"], lambda r: (r["itemType"], r["itemGrade"]))
    premium = unique(tables["URU_PREMIUM"]["list"], lambda r: r["itemid"])
    items = {}
    for key, data in sorted(raw_items.items()):
        type_id, grade = data["itemType"], data["grade"]
        if type_id not in (108, 122):
            continue
        if key <= 0 or not 1 <= grade < 10 or data["maxStackCount"] <= 0 or data["sellPrice"] < 0:
            raise ValueError(f"invalid inventory Uru {key}")
        level = levels.get((type_id, grade))
        group = level["awakenMaterialGroup"] if level else 0
        next_id, jackpot = (0, 0)
        if group:
            if type_id != 122 or grade not in (6, 7):
                raise ValueError(f"unexpected awakening stage {key}")
            next_id, jackpot = key + 1, key + 8 - grade
            for target in {next_id, jackpot}:
                dest = raw_items[target]
                if dest["itemType"] != type_id or dest["grade"] != grade + target - key:
                    raise ValueError(f"invalid Odin item chain {key}")
                if [premium[key][k] for k in ("optionType1", "optionType2")] != [
                        premium[target][k] for k in ("optionType1", "optionType2")]:
                    raise ValueError(f"Odin attributes change on awakening {key}")
        items[key] = dict(id=key, type=type_id, grade=grade, stack=data["maxStackCount"],
                          sell=data["sellPrice"], unequip=level["unEquipPrice"] if level else None,
                          awakenGroup=group, next=next_id, jackpot=jackpot)
    config = tables["GAME_CONFIG"]
    slots = config["EQUIP_SLOT_AMP_UNLOCK_COUNT"]
    if slots != 5:
        raise ValueError("unexpected Uru slot shape")
    amp = []
    for row in tables["URU_AMP"]["list"]:
        indexes = [row[f"ampSlot{i}"] - 1 for i in range(1, slots + 1) if row[f"ampSlot{i}"] > 0]
        if not indexes or len(indexes) != len(set(indexes)) or max(indexes) >= slots or row["ampRate"] <= 0:
            raise ValueError("invalid amp pattern")
        amp.append(dict(weight=row["ampRate"], slots=sorted(indexes)))
    if sum(x["weight"] for x in amp) != SCALE:
        raise ValueError("invalid amp weights")
    awaken = {}
    for r in tables["URU_AWAKEN_MATERIAL"]["values"]:
        k = f"{r['awakenMaterialGroup']}:{r['itemType']}:{r['itemGrade']}"
        dust = raw_items[r["awakenPriceValue2"]]
        rate = round(r["awakenJackpotProb"] * SCALE)
        if k in awaken or r["awakenPriceType1"] != 2 or r["awakenPriceType2"] != 100 or not 0 <= rate <= SCALE:
            raise ValueError("unknown awakening material/currency")
        awaken[k] = dict(coin=r["awakenPriceQty1"], dust=dust["itemID"], dustType=dust["itemType"],
                         quantity=r["awakenPriceQty2"], chance=rate)
    ticket_ids = sorted(r["itemID"] for r in raw_items.values() if r["itemType"] == 341)
    if not ticket_ids:
        raise ValueError("missing amp tickets")
    recipes = {(r["materialGrade"], r["randomPickId"], r["composePrice"]) for r in tables["URU_COMPOSE"]["list"]}
    needed = {r[1] for r in recipes}
    randoms = tables["RANDOM_PICK"]
    pos = 0
    candidates = {}
    for key, n in zip(randoms["keys"], randoms["counts"], strict=True):
        if key in needed:
            group = randoms["values"][pos:pos+n]
            if any(r["Type"] != 100 or r["value"] not in items or r["qty"] != 1 for r in group):
                raise ValueError(f"unexpected Uru pool row {key}")
            candidates[key] = {r["value"]: dict(hl=r["highlightCount"], jp=r["jackpot"]) for r in group}
            if len(candidates[key]) != n:
                raise ValueError(f"duplicate Uru pool row {key}")
        pos += n
    if candidates.keys() != needed or any(not group for group in candidates.values()):
        raise ValueError("missing current Uru compose candidates")
    result = dict(sourceVersion="12.4.1", bundleSha256=hashlib.sha256(bundle.read_bytes()).hexdigest(),
                  slotCount=slots, unlockStage=config["UNLOCK_URU_STAGE"], ampCoin=config["EQUIP_SLOT_AMP_PRICE"],
                  ampBatch=config["URU_AUTO_AMP_COUNT"], tickets=ticket_ids, items=items, amp=amp, awaken=awaken,
                  composeMaterialCount=config["URU_COMPOSE_MATERIAL_COUNT"], composeMax=config["URU_COMPOSE_BUNDLE_MAX"],
                  composeCandidates=[dict(grade=grade, pool=pool, coin=coin, items=dict(sorted(candidates[pool].items())))
                                     for grade, pool, coin in sorted(recipes)])
    output.parent.mkdir(parents=True, exist_ok=True)
    with NamedTemporaryFile(dir=output.parent, delete=False) as f:
        f.write((json.dumps(result, separators=(",", ":")) + "\n").encode())
        temp = f.name
    try:
        os.replace(temp, output)
    finally:
        Path(temp).unlink(missing_ok=True)
    print(len(items), len(amp), len(awaken), len(recipes), hashlib.sha256(output.read_bytes()).hexdigest())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    extract(args.bundle, args.output)
