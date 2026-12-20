"""Extract Shadowland VIP reset allowances and publicly defined random-mail draws."""

from collections import defaultdict


def extract_shadowland_rules(shadowland, vip_rows, action_abilities, random_pick, probability_partition, item_rows):
    reset_effects = {}
    token_bonuses = set()
    for row in action_abilities:
        if row["abilityId"] == 11135:
            bonus = row["_param0"]["value"]
            if int(bonus) != bonus or bonus < 0:
                raise ValueError("Shadowland term benefit has an invalid regular-floor bonus")
            token_bonuses.add(int(bonus))
        if row["abilityId"] != 12024:
            continue
        copies = row["_param0"]["value"]
        group = row["groupId"]
        if int(copies) != copies or copies <= 0 or group in reset_effects:
            raise ValueError(f"Shadowland VIP reset effect {group} is ambiguous")
        reset_effects[group] = int(copies)

    vip_resets = {}
    for row in vip_rows:
        effects = [reset_effects[int(value)] for key, value in row.items()
                   if key.startswith("VIP_EFFECT_") and int(value) in reset_effects]
        if len(effects) > 1:
            raise ValueError(f"VIP {row['ID']} repeats the Shadowland hero reset effect")
        if effects:
            level = int(row["ID"])
            if level in vip_resets:
                raise ValueError(f"Duplicate VIP level {level}")
            vip_resets[level] = effects[0]
    if not vip_resets:
        raise ValueError("No Shadowland hero reset allowance was found in VIP")
    if len(token_bonuses) > 1:
        raise ValueError("Shadowland term benefits disagree on the regular-floor token amount")

    requested = set()
    for row in shadowland["SHADOWLAND_FLOOR"]:
        if row["FIRST_CLEAR_REWARD_TYPE"] == 300:
            requested.add(row["FIRST_CLEAR_REWARD_VALUE"])
    for row in shadowland["SHADOWLAND_REWARD"]:
        requested.update(row[f"REWARD_VALUE_{slot}"] for slot in range(1, 4)
                         if row[f"REWARD_TYPE_{slot}"] == 300)
    for row in shadowland["SHADOWLAND_INFINITE_REWARD"]:
        requested.update(row[f"rewardValue{slot}"] for slot in range(1, 3) if row[f"rewardType{slot}"] == 300)

    # Native ShadowlandRandomReward.SetData reads ItemData.useValue, then its preview
    # callback supplies that group key to DBTable.GetRandomPickList.
    boxes = {row["itemID"]: row["useValue"] for row in item_rows if row["itemID"] in requested and row["itemType"] == 300}
    if set(boxes) != requested:
        raise ValueError(f"Shadowland reward pools lacking current type-300 box definitions: {sorted(requested - boxes.keys())}")
    by_group = defaultdict(list)
    for pool, group in boxes.items():
        by_group[group].append(pool)
    candidates = defaultdict(list)
    offset = 0
    for key, count in zip(random_pick["keys"], random_pick["counts"], strict=True):
        for pool in by_group.get(key, ()):
            candidates[pool].extend(random_pick["values"][offset:offset + count])
        offset += count
    if offset != len(random_pick["values"]):
        raise ValueError("Shadowland RANDOM_PICK index does not cover its rows")

    draws = {}
    odds_groups = {}
    if probability_partition is not None:
        for group in probability_partition["groups"]:
            pool = group["c2"]
            if pool not in candidates and pool != 1808:
                continue
            start = group["start"]
            odds = probability_partition["rows"][start:start + group["count"]]
            if len(odds) != group["count"] or sum(row["prob"] for row in odds) != 1_000_000 or pool in odds_groups:
                raise ValueError(f"Invalid or duplicate published Shadowland draw {pool}")
            odds_groups[pool] = odds
            if pool in candidates:
                draws[pool] = match_published_odds(pool, candidates[pool], odds)

    unpublished = sorted(requested - draws.keys())
    fixed_pools = []
    item_types = {row["itemID"]: row["itemType"] for row in item_rows}
    for pool in unpublished:
        rows = candidates[pool]
        if len(rows) != 1:
            continue
        row = rows[0]
        if row["Type"] != 100 or row["qty"] != 1 or row["value"] not in item_types:
            raise ValueError(f"Unknown equipment template for the one-outcome Shadowland box {pool}")
        draws[pool] = [{"type": row["Type"], "value": row["value"], "quantity": row["qty"],
                        "weight": 1_000_000, "highlight": row["highlightCount"], "jackpot": row["jackpot"]}]
        fixed_pools.append(pool)
    equal_weight_pools = []
    # Approved local rule for the six named boxes. The current native tables
    # define candidates and quantities for these boxes without public odds.
    for pool in sorted(requested.intersection({1055, 1066, 1067, 1126, 1154, 1155}) - draws.keys()):
        rows = sorted(candidates[pool], key=lambda row: (row["value"], row["Type"], row["qty"]))
        if not rows or len({(row["Type"], row["value"], row["qty"]) for row in rows}) != len(rows):
            raise ValueError(f"Invalid static candidates for the approved local Shadowland draw {pool}")
        if any(row["Type"] not in (3, 100) or row["qty"] <= 0 for row in rows):
            raise ValueError(f"Unsupported outcome for the local Shadowland draw {pool}")
        weight, remainder = divmod(1_000_000, len(rows))
        draws[pool] = [{"type": row["Type"], "value": row["value"], "quantity": row["qty"],
                       "weight": weight + (index < remainder), "highlight": row["highlightCount"],
                       "jackpot": row["jackpot"]} for index, row in enumerate(rows)]
        equal_weight_pools.append(pool)

    aliases = {}
    if 1130 in requested and 1130 not in draws and 1808 in odds_groups:
        # Approved transfer of 1808's public odds to the identically constituted
        # 1130 box. Its presentation metadata comes from 1130's own table.
        draws[1130] = match_published_odds(1130, candidates[1130], odds_groups[1808])
        aliases[1130] = 1808

    rules = {"vipResets": vip_resets, "shadowlandDraws": draws, "unpublishedDrawPools": unpublished,
             "localEqualWeightDrawPools": equal_weight_pools,
             "fixedTemplateDrawPools": fixed_pools,
             "localDrawWeightAliases": aliases,
             "unavailableDrawPools": sorted(requested - draws.keys()),
             # Approved local rule. Derive eligible stages directly from the current ordinary table.
             "useUniformInfiniteStages": True}
    if token_bonuses:
        # The localized timed benefit explicitly advertises 10% beyond the ordinary floors.
        rules["tokenBenefit"] = {"ability": 11135, "regularExtra": token_bonuses.pop(), "infinitePercent": 10}
    return rules


def match_published_odds(pool, candidates, odds):
    matching = {}
    for candidate in candidates:
        key = (candidate["Type"], candidate["value"], candidate["qty"])
        if key in matching:
            raise ValueError(f"Shadowland pool {pool} repeats a static outcome")
        matching[key] = candidate
    draw = []
    for row in odds:
        quantity = row["min"]
        value = int(row["value"])
        kind, item = (3, 0) if value == 1 else (100, value)
        if (row["type"] != 2 or row["format"] != 3 or row["max"] != quantity
                or quantity <= 0 or row["prob"] < 0 or item < 0):
            raise ValueError(f"Unknown Shadowland published outcome shape in pool {pool}")
        candidate = matching.pop((kind, item, quantity), None)
        if candidate is None:
            raise ValueError(f"Shadowland odds for pool {pool} conflict with its static candidates")
        draw.append({"type": kind, "value": item, "quantity": quantity, "weight": row["prob"],
                     "highlight": candidate["highlightCount"], "jackpot": candidate["jackpot"]})
    if matching:
        raise ValueError(f"Shadowland odds for pool {pool} omit static outcomes")
    return draw


def extract_shadowland_quest(config, random_pick):
    pool = config["SHADOWLAND_QUEST_REWARD_PICK"]
    if pool == 0:
        return None
    offset = 0
    for key, count in zip(random_pick["keys"], random_pick["counts"], strict=True):
        if key == pool:
            rows = random_pick["values"][offset:offset + count]
            break
        offset += count
    else:
        raise ValueError(f"Missing Shadowland quest reward pool {pool}")
    outcomes = sorted((row["Type"], row["value"], row["qty"]) for row in rows)
    if not outcomes or len(outcomes) != count or len(set(outcomes)) != count or any(
        quantity <= 0 or not (kind == 3 and item == 0 or kind == 100 and item > 0)
        for kind, item, quantity in outcomes
    ):
        raise ValueError(f"Invalid Shadowland quest outcomes in pool {pool}")
    # ShadowLandQuestInfo.SetData accepts these stage types for the regular-mode panel.
    # The approved local rule selects one current outcome uniformly.
    return {"pool": pool, "minimumGrade": config["SHADOWLAND_QUEST_VALUE"],
            "requiredHeroes": config["SHADOWLAND_QUEST_COMPLETE_VALUE"], "stageTypes": [23, 24, 25, 26, 35],
            "candidates": [{"type": kind, "value": item, "quantity": quantity}
                           for kind, item, quantity in outcomes]}
