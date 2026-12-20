"""Export World Boss potential and reward details from the current text tables."""

import base64
import csv
from collections import defaultdict

from extract_artifact_content import multimap
from extract_war_content import published_draws


def boss_potential_search(heroes, script):
    """Build search-point awards from HERO_POTENTIAL and HERO_POTENTIAL_SEARCH."""
    point_table = base64.b64decode(script, validate=True).decode("utf-16")
    potential = {row["potentialId"]: row for row in heroes}
    candidates = defaultdict(lambda: defaultdict(int))
    for row in csv.DictReader(point_table.splitlines(), delimiter="\t"):
        identity = int(row["POTENTIAL_ID"])
        odds = int(row["POINT_PROB"])
        amount = int(row["POINT_QTY"])
        if identity not in potential or odds <= 0 or amount <= 0:
            raise ValueError(f"Unknown or invalid World Boss potential search row {identity}")
        candidates[identity][amount] += odds
    result = []
    for identity, choices in sorted(candidates.items()):
        if sum(choices.values()) != 1_000_000:
            raise ValueError(f"World Boss potential search odds do not sum to 1,000,000 for {identity}")
        row = potential[identity]
        result.append({"group": row["heroGroupID"], "grade": row["potentialGrade"],
                       "outcomes": [{"points": amount, "weight": weight} for amount, weight in sorted(choices.items())]})
    keys = {(row["group"], row["grade"]) for row in result}
    if len(result) != len(keys):
        raise ValueError("Duplicate World Boss hero potential search grade")
    return result


def world_boss_rewards(rows, random_pick, probability_partition, bonus_selector, master_levels=()):
    references = {row["RandomReward"] for row in rows if row["Type"] == 0 and row["RandomReward"]}
    book_items = {row["value"] for row in multimap(random_pick, {bonus_selector})[bonus_selector]}
    books = {}
    for pool, candidates in multimap(random_pick, references).items():
        if {row["value"] for row in candidates} != book_items:
            continue
        if any(row["Type"] != 100 or row["qty"] != 1 for row in candidates):
            raise ValueError(f"Unexpected Titan's Record reward in pool {pool}")
        books[str(pool)] = [{"item": row["value"], "favored": row["highlightCount"] > 0} for row in candidates]
    pools = {row["RewardValue"] for row in rows if row["Type"] == 1 and row["RewardType"] == 300}
    pools.update(row["RewardValue"] for row in rows if row["Type"] == 0 and row["RewardType"] == 300)
    pools.update(row["rewardValue"] for row in master_levels if row["rewardType"] == 300)
    # Basic J.A.R.V.I.S. boxes are awarded independently of the rare reward draw.
    chip_pools = sorted(pool for pool in pools if 13909 <= pool <= 13915)
    rare_picks = {}
    for pool, candidates in multimap(random_pick, {13567}).items():
        if any(row["Type"] != 100 or row["qty"] != 1 for row in candidates):
            raise ValueError(f"Unexpected World Boss rare reward in pool {pool}")
        rare_picks[str(pool)] = [{"type": row["Type"], "value": row["value"], "quantity": row["qty"]}
                                 for row in candidates]
    return {"bookItems": sorted(book_items), "bookPools": books,
            "chipPools": chip_pools, "rarePicks": rare_picks,
            "draws": published_draws(random_pick, probability_partition, pools)}
