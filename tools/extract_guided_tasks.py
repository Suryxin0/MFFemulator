"""Extract guided quest and guide-tip rules from the target text bundle."""

import argparse
import hashlib
import json
from pathlib import Path

from extract_artifact_content import keyed
from extract_sword_content import read_tables


def reward(kind, value, quantity):
    return dict(type=kind, value=value, quantity=quantity)


def build(path, version):
    names = {"GROWTH_MISSION", "ACHIEVEMENTS", "GAME_CONFIG", "HERO_LIST", "HERO_AWAKENING",
             "TIP", "TIP_PAGE", "ACADEMY_STEP_MISSION"}
    tables = read_tables(path, names)
    config = tables["GAME_CONFIG"]
    heroes = keyed(tables["HERO_LIST"])
    awakening = {row["heroGroupId"]: row for row in tables["HERO_AWAKENING"]["values"]
                 if row["awakeningLevel"] == 1}
    missions = []
    groups = set()
    for row in tables["GROWTH_MISSION"]["list"]:
        hero = heroes[row["heroId"]]
        group = row["heroGroupId"]
        assert hero["groupId"] == group
        groups.add(row["achievementsGroupId"])
        missions.append(dict(id=row["growthMissionId"], group=row["achievementsGroupId"], heroGroup=group,
                             hero=row["heroId"], tier=row["tierType"], paid=row["goodsUse"] != 0,
                             biometric=hero["heroMapId"], masteryMaterial=awakening[group]["awakeningItemId"],
                             tierMaterial=1130001 + hero["classType"]))
    objectives = []
    for row in tables["ACHIEVEMENTS"]["values"]:
        if not row["apply"] or row["categoryId"] != 1100 or row["groupId"] not in groups:
            continue
        objectives.append(dict(id=row["id"], group=row["groupId"], prerequisite=row["requestId"],
                               activity=row["acheieveType"], value1=row["value1"], value2=row["value2"],
                               goal=row["complete"], rewards=[reward(x["Type"], x["value"], x["qty"])
                                                             for x in row["rewards"]]))
    tips = {row["tipId"]: row["unlockStageId"] for row in tables["TIP"]["list"]}
    pages = [dict(id=row["pageId"], stage=tips[row["tipId"]],
                  reward=reward(row["rewardType"], row["rewardValue"], row["rewardQty"]))
             for row in tables["TIP_PAGE"]["list"] if row["rewardType"] > 0]
    academy = [dict(id=row["missionId"], next=row["nextId"], score=row["completeScore"],
                    reward=reward(row["rewardType"], row["rewardValue"], row["rewardQty"]))
               for row in tables["ACADEMY_STEP_MISSION"]["list"]]
    return dict(schemaVersion=1, sourceVersion=version, bundleSha256=hashlib.sha256(path.read_bytes()).hexdigest(),
                unlockStage=config["GROWTH_MISSION_UNLOCK_STAGE_NEW"],
                tierThreeRequired=config["GROWTH_MISSION_TIER3_CONDITION"],
                tierThreeLimit=config["GROWTH_MISSION_TIER3_STEP_MAX"], missions=missions, objectives=objectives,
                tips=pages, academy=academy)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--client", required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    data = build(args.bundle, args.client)
    args.output.write_bytes((json.dumps(data, ensure_ascii=False, sort_keys=True, separators=(",", ":")) + "\n").encode())
    print(f"{len(data['missions'])} guided quests, {len(data['objectives'])} steps, {len(data['tips'])} tip rewards, "
          f"{len(data['academy'])} academy stages")
