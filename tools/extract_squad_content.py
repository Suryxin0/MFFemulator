"""Build the collaboration collection catalog from the target text bundle."""
import argparse
import hashlib
import json
from collections import defaultdict
from pathlib import Path

from extract_artifact_content import keyed, multimap, unique
from extract_sword_content import read_tables


TABLES = {
    "GAME_CONFIG", "ITEM", "SQUAD", "SQUAD_COLLECTION", "SQUAD_ACHIEVEMENT",
    "SQUAD_OPTION", "SQUAD_SPECIAL_OPTION", "SQUAD_TOKEN", "SQUAD_UNIT",
}


def build(tables, version, digest):
    config = tables["GAME_CONFIG"]
    items = keyed(tables["ITEM"])
    members = multimap(tables["SQUAD"])
    collections = multimap(tables["SQUAD_COLLECTION"])
    achievements = keyed(tables["SQUAD_ACHIEVEMENT"])
    options = multimap(tables["SQUAD_OPTION"])
    specials = multimap(tables["SQUAD_SPECIAL_OPTION"])
    tokens = keyed(tables["SQUAD_TOKEN"])
    units = multimap(tables["SQUAD_UNIT"])
    common = config["SQUAD_COMMON_SPECIAL_TOKEN"]
    if not (members.keys() == collections.keys() == specials.keys() == tokens.keys()):
        raise ValueError("squad group coverage differs across tables")
    if any(items[token]["itemType"] != 601 for token in [common, *(r["specialToken"] for r in tokens.values())]):
        raise ValueError("squad token item types changed")
    if len({row["skillId"] for rows in options.values() for row in rows}) != sum(map(len, options.values())):
        raise ValueError("duplicate squad option skill")
    if achievements.keys() != options.keys() or {a["achieveId"] for rows in collections.values() for a in rows} != achievements.keys():
        raise ValueError("squad achievement coverage differs across tables")
    groups = {}
    for squad_id, rows in collections.items():
        members_by_group = [r["heroGroupId"] for r in members[squad_id]]
        token = tokens[squad_id]["specialToken"]
        special = unique(specials[squad_id], lambda r: r["squadLevel"], "squad special level")
        if sorted(special) != list(range(len(special))) or any(
                not 0 <= r["successProb"] <= 10000 or r["lvupPrice"] < 0 for r in special.values()):
            raise ValueError(f"invalid special option ladder for squad {squad_id}")
        stages = []
        tiers = unique(rows, lambda r: r["achieveLevel"], "squad achievement tier")
        if sorted(tiers) != list(range(1, len(tiers) + 1)):
            raise ValueError(f"invalid achievement ladder for squad {squad_id}")
        for level, link in sorted(tiers.items()):
            aid = link["achieveId"]
            rule = achievements[aid]
            kind = rule["achieveType"]
            target = rule["achieveValue1"]
            if rule["rewardType"] != 100 or rule["rewardValue"] != token or rule["rewardQty"] <= 0:
                raise ValueError(f"unknown reward semantics for squad achievement {aid}")
            if kind in (101, 102) and target == squad_id:
                required = members_by_group
            elif kind in (201, 202) and all(r["unitType"] == kind - 200 for r in units[target]):
                required = [r["unitValue"] for r in units[target]]
            else:
                raise ValueError(f"unknown condition semantics for squad achievement {aid}")
            ladders = defaultdict(list)
            for option in options[aid]:
                ladders[option["optionNum"]].append(option)
            for ladder in ladders.values():
                ladder.sort(key=lambda row: row["squadOptionLevel"])
                if [r["squadOptionLevel"] for r in ladder] != list(range(1, config["SQUAD_OPTION_MAX_LEVEL"] + 1)):
                    raise ValueError(f"incomplete option ladder for squad achievement {aid}")
            stages.append(dict(achievementId=aid, level=level, conditionType=kind, threshold=rule["achieveValue2"],
                               requiredCount=rule["completeValue"], members=required, tokens=rule["rewardQty"],
                               options=ladders))
        groups[squad_id] = dict(token=token, goodsId=tokens[squad_id]["goodsId"], achievements=stages, special=special)
    return dict(sourceVersion=version, bundleSha256=digest, commonToken=common,
                changeCrystals=config["SQUAD_OPTION_CHANGE_PIRCE"], groups=groups)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    digest = hashlib.sha256(args.bundle.read_bytes()).hexdigest()
    content = build(read_tables(args.bundle, TABLES), args.version, digest)
    body = (json.dumps(content, sort_keys=True, separators=(",", ":"), allow_nan=False) + "\n").encode("utf-8")
    args.output.write_bytes(body)
    print(f"{len(content['groups'])} groups, SHA-256 {hashlib.sha256(body).hexdigest()}")


if __name__ == "__main__":
    main()
