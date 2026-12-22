"""Build current mailbox selector and Agent tables from the target text bundle."""
import argparse
import gzip
import hashlib
import json
from pathlib import Path

from extract_artifact_content import keyed, multimap, unique
from extract_sword_content import read_tables


def extract(bundle, mailbox_weights):
    tables = read_tables(bundle, {
        "ITEM", "RANDOM_PICK", "GAME_CONFIG", "AGENT_LV_ENCHANT", "AGENT_LV_ENCHANT_EXP", "AGENT_LV_ABILITY",
        "HERO_LIST", "HERO_POTENTIAL", "ITEM_PACKAGE",
    })
    items = keyed(tables["ITEM"])
    selectors = {r["useValue"] for r in items.values() if r["itemType"] == 307}
    local_random = {int(pool): {int(qty): weight for qty, weight in weights.items()}
                    for pool, weights in mailbox_weights.items()}
    pools = multimap(tables["RANDOM_PICK"], selectors | local_random.keys())
    # Preserve mixed and domain-specific candidates so a caller can determine
    # whether the complete pool is supported by its reward providers.
    choices = {pool: [dict(type=row["Type"], value=row["value"], quantity=row["qty"],
                          highlight=row["highlightCount"], jackpot=row["jackpot"]) for row in rows]
               for pool, rows in pools.items() if pool in selectors}
    if 2160 not in choices or any(r["type"] != 100 or r["value"] not in items for r in choices[2160]):
        raise ValueError("The same-version captured mailbox selector no longer maps to items.")
    config = tables["GAME_CONFIG"]
    heroes = keyed(tables["HERO_LIST"])
    starting_tiers = unique((row for row in heroes.values() if row["isVisible"] and
                             not row["uniformGroupId"] and row["grade"] == 1),
                            lambda row: row["groupId"], "initial hero")
    potentials = unique(tables["HERO_POTENTIAL"]["list"],
                        lambda row: (row["heroGroupID"], row["potentialGrade"]), "hero potential")
    tier3_legacy_potential = config["FIRST_POTENTIAL_MAX_LEVEL"] + 1
    advancement = {
        3: (config["FIRST_POTENTIAL_MAX_LEVEL"], config["REQ_INFINITY_UPGRADE_LEVEL"]),
        4: (config["SECOND_POTENTIAL_MAX_LEVEL"], config["REQ_INFINITY_UPGRADE_LEVEL_TIER4"]),
    }

    def hero_delivery(rows, legacy=False):
        result = {}
        for row in rows:
            hero = heroes.get(row["value"])
            if (row["qty"] != 1 or not hero or hero["uniformGroupId"]
                    or hero["tier"] not in (1, 2, 3, 4) or hero["heroMapRefundCount"] <= 0
                    or items.get(hero["heroMapId"], {}).get("itemType") != 100):
                return {}
            tier = hero["tier"]
            if legacy and (tier == 4 or tier > 1 and hero["grade"] != 6
                           or tier == 3 and (hero["groupId"], tier3_legacy_potential) not in potentials):
                return {}
            grant = dict(fragment=hero["heroMapId"], refund=hero["heroMapRefundCount"])
            if not legacy and tier > 1 and hero["grade"] < 6:
                if starting_tiers.get(hero["groupId"], {}).get("tier") != tier:
                    return {}
            elif not legacy and tier in advancement:
                grade, level = advancement[tier]
                potential = potentials.get((hero["groupId"], grade))
                if hero["grade"] != 6 or not potential or potential["heroMaxLevel"] != level:
                    return {}
                grant["potential"] = grade
            result[row["value"]] = grant
        return result

    hero_selectors = {}
    for pool_id in selectors:
        candidates = pools[pool_id]
        if all(row["Type"] == 200 for row in candidates):
            delivery = hero_delivery(candidates, legacy=True) or hero_delivery(candidates)
            if delivery and len(delivery) == len(candidates):
                hero_selectors[pool_id] = delivery
    package_heroes = {}
    for package_id, package in keyed(tables["ITEM_PACKAGE"]).items():
        candidates = [row for row in package["list"] if row["Type"] == 200]
        delivery = hero_delivery(candidates, legacy=True) or hero_delivery(candidates)
        if delivery:
            package_heroes[package_id] = delivery
    random_heroes = {}
    for pool, candidates in multimap(tables["RANDOM_PICK"]).items():
        delivery = hero_delivery(row for row in candidates if row["Type"] == 200)
        if delivery:
            random_heroes[pool] = delivery
    random = {}
    for pool, weights in local_random.items():
        candidates = unique(pools[pool], lambda r: r["qty"], "mail random gold quantity")
        if candidates.keys() != weights.keys() or any(r["Type"] != 3 or r["value"] != 0 for r in candidates.values()):
            raise ValueError("Local random-mail weights do not match current gold candidates.")
        if min(weights.values()) < 0 or sum(weights.values()) != 1_000_000:
            raise ValueError("Local random-mail weights do not form a full distribution.")
        random[pool] = [dict(weight=weights[qty], reward=dict(type=3, value=0, quantity=qty)) for qty in sorted(weights)]
    enchant = unique(tables["AGENT_LV_ENCHANT"]["list"], lambda r: (r["itemType"], r["itemGrade"]), "Agent material")
    levels = unique(tables["AGENT_LV_ENCHANT_EXP"]["list"], lambda r: r["enchantLv"], "Agent enchant level")
    abilities = keyed(tables["AGENT_LV_ABILITY"])
    tokens = [i for i, r in items.items() if r["itemType"] == 121]
    if len(tokens) != 1 or levels.keys() != set(range(len(levels))) or not enchant or not abilities:
        raise ValueError("Incomplete Agent tables.")
    metadata = dict(schemaVersion=1, bundleSha256=hashlib.sha256(bundle.read_bytes()).hexdigest())
    return (dict(metadata | {"schemaVersion": 2}, selectors=choices, localRandom=random,
                 heroSelectors=hero_selectors, packageHeroes=package_heroes, heroRandomRewards=random_heroes),
            dict(metadata, tokenItemId=tokens[0], resetGold=config["AGENT_RESET_COST"],
                 enchantMaterials=list(enchant.values()), enchantThresholds=[int(levels[i]["maxExp"]) for i in range(len(levels))],
                 abilities=abilities))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--mailbox-weights", type=Path, required=True)
    args = parser.parse_args()
    mail, agent = extract(args.bundle, json.loads(args.mailbox_weights.read_text(encoding="utf-8")))
    for name, content in (("mailbox-content.json.gz", mail), ("agent-content.json.gz", agent)):
        payload = (json.dumps(content, sort_keys=True, separators=(",", ":")) + "\n").encode("utf-8")
        (args.output / name).write_bytes(gzip.compress(payload, mtime=0))


if __name__ == "__main__":
    main()
