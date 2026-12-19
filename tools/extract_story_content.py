"""Extract Story campaign stages from current tables and legacy wire shapes."""

import argparse
import copy
import hashlib
import json
from pathlib import Path


def extract(bundle: Path, capture: Path, output: Path, tables_dir: Path | None = None,
            finish_capture: Path | None = None, stage_ids: tuple[int, ...] = (490101,),
            all_campaign: bool = False) -> None:
    wanted = {"STAGE", "STORY_FIRST_CLEAR_REWARD", "STORY_CLEAR_REWARD", "STORY_EXP", "ITEM"}
    if all_campaign:
        wanted.add("STORY_THEME")
    tables = {}
    if tables_dir is not None:
        for name in sorted(wanted):
            tree = json.loads((tables_dir / (name + ".json")).read_bytes())
            if tree.get("m_Name") != name:
                raise ValueError(f"Wrong table identity: {name}")
            tables[name] = tree["values"]
    else:
        import UnityPy
        for obj in UnityPy.load(str(bundle)).objects:
            if obj.type.name != "MonoBehaviour":
                continue
            tree = obj.read_typetree()
            if tree.get("m_Name") in wanted:
                tables[tree["m_Name"]] = tree["values"]
    campaign_types = (49, 50)
    stage_table = {row["stageId"]: row for row in tables["STAGE"] if row["stageType"] in campaign_types}
    selected = sorted(stage_table.values(), key=lambda row: row["stageId"]) if all_campaign else [
        stage_table[stage_id] for stage_id in stage_ids]
    experience = {row["stageId"]: row for row in tables["STORY_EXP"]}
    if any(row["stageType"] == 49 and row["stageId"] not in experience for row in selected):
        raise ValueError("Missing ordinary Story experience row")
    stage = selected[0]
    items = {x["itemID"]: x for x in tables["ITEM"]}
    def reward(row, first_clear):
        item = items.get(row["rewardValue"], {})
        if row["rewardType"] != 3 and (not item or item.get("maxStackCount", 0) <= 0):
            raise ValueError(f"Missing current item metadata for reward {row['rewardValue']}")
        return {"type": row["rewardType"], "value": row["rewardValue"],
                "minQuantity": row["rewardQty"] if first_clear else row["rewardQtyMin"],
                "maxQuantity": row["rewardQty"] if first_clear else row["rewardQtyMax"],
                "probability": 1000000 if first_clear else row["prob"],
                "itemType": item.get("itemType", 0), "maxStack": item.get("maxStackCount", 0)}
    source = json.loads(capture.read_bytes())
    info = copy.deepcopy(source["operations"]["GetStoryInfo"]["response"]["desc"])
    info.pop("ugi", None)
    # Fresh account state. Captured progress belongs to the source account.
    for theme in info["themeInfo"]:
        for mode in ("normalInfo", "ultimateInfo"):
            theme[mode]["firstReward"] = []
            theme[mode]["firstRewardResetTime"] = 0
            theme[mode]["stageID"] = stage["stageId"] if theme["themeID"] == 1 and mode == "normalInfo" else 0
    info["achievement"] = []
    info["sbhsList"] = []
    info["sbhsEndTime"] = 0
    stages = []
    for current in selected:
        stage_id = current["stageId"]
        theme = current["stageAct"] if all_campaign else current.get("stageAct", 1)
        following = sorted(x["stageId"] for x in stage_table.values()
                           if x["stageType"] == current["stageType"] and x.get("stageAct", 1) == theme
                           and x["stageId"] > stage_id)
        exp = experience.get(stage_id, {})
        stages.append({"stageId": stage_id, "nextStageId": following[0] if following else stage_id,
                       "themeId": theme, "energyCost": current["requireTicketCount_"],
                       "heroExp": exp.get("heroExp", 0), "heroExpFirst": exp.get("heroExpFirst", 0),
                       "firstRewards": [reward(x, True) for x in tables["STORY_FIRST_CLEAR_REWARD"] if x["stageId"] == stage_id],
                       "clearRewards": [reward(x, False) for x in tables["STORY_CLEAR_REWARD"] if x["stageId"] == stage_id]})
        if all_campaign:
            stages[-1]["isUltimate"] = current["stageType"] == 50
            stages[-1]["chapter"] = current["chapter"]
            stages[-1]["requiredClearStages"] = [x for x in (
                current["requireClearStageId"], current["requireClearStageId2"]) if x]
    result = {"sourceVersion": "12.4.1", "wireShapeVersion": "12.2.0",
              "bundleSha256": hashlib.sha256(bundle.read_bytes()).hexdigest(),
              "wireShapeSha256": hashlib.sha256(capture.read_bytes()).hexdigest(),
              "info": info, "stages": stages}
    if all_campaign:
        result["themeUnlockStages"] = {row["themeId"]: row["openFreemode"] for row in tables["STORY_THEME"]}
    if finish_capture is not None:
        finish = json.loads(finish_capture.read_bytes())
        if finish["request"]["plaintext"].split("?", 1)[0] != "FinishStory":
            raise ValueError("Finish capture must contain FinishStory")
        desc = json.loads(finish["response"]["plaintext"])["desc"]
        # Preserve the captured neutral learning-task shape; never copy its
        # heroes, balances, item instances, achievements or completed stages.
        result["finishInfo"] = {"sagInfo": desc["sagInfo"]}
        result["finishWireShapeSha256"] = hashlib.sha256(finish_capture.read_bytes()).hexdigest()
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--shape", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--tables-dir", type=Path, help="Use previously exported Unity table trees")
    parser.add_argument("--finish-capture", type=Path)
    parser.add_argument("--stages", default="490101", help="Comma-separated supported stage IDs")
    parser.add_argument("--all-campaign", action="store_true", help="Export all normal and ultimate campaign stages")
    args = parser.parse_args()
    extract(args.bundle, args.shape, args.output, args.tables_dir, args.finish_capture,
            tuple(int(x) for x in args.stages.split(",")), args.all_campaign)
