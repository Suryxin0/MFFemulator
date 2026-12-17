import json
from pathlib import Path
import tempfile
import unittest

from tools.extract_skill_content import extract as extract_skills
from tools.extract_story_content import extract as extract_story


class GrowthContentExtractionTests(unittest.TestCase):
    @staticmethod
    def write(root, name, value):
        path = root / name
        path.write_text(json.dumps(value), encoding="utf-8")
        return path

    def test_skill_current_prices_and_neutral_response_replace_captured_account_data(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            catalog = self.write(root, "catalog.json", {"source": {"sha256": "current-bundle"}, "transitions": {
                "ordinary": {"skill_group_id": 1000135, "from_skill": 100013501, "to_skill": 100013502,
                             "hero_group_id": 1, "coin_cost": 50000, "required_hero_level": 10,
                             "material_id": 0, "material_qty": 0},
                "advanced": {"skill_group_id": 1000135, "from_skill": 100013506, "to_skill": 100013507,
                             "hero_group_id": 1, "coin_cost": 448000, "required_hero_level": 72,
                             "material_id": 9, "material_qty": 5},
                "other": {"skill_group_id": 20}}})
            starter = self.write(root, "starter.json", {"characters": [{"detailsJson": '{"skill":[100013501]}'}]})
            capture = self.write(root, "capture.json", {"request": {"plaintext": "EnhanceSkill?heroID=7"},
                "response": {"codec": "plain", "plaintext": json.dumps({"desc": {
                    "achievement": [{"acc": 999}], "gq": {"gqdata": "private-quest"},
                    "skill": [42], "coin": 99999999, "ugi": {"userSecret": "do-not-copy"}}})}})
            common = self.write(root, "common.json", {"response": {"desc": {"achievement": [], "gq": {"gqdata": 0}}}})
            output = root / "skills.json"
            extract_skills(catalog, capture, starter, common, output, root / "fixture.json")
            result = json.loads(output.read_bytes())
            self.assertEqual(50000, result["transitions"]["ordinary"]["coinCost"])
            self.assertEqual(2, len(result["transitions"]))
            self.assertEqual({"9": 5}, result["transitions"]["advanced"]["materials"])
            self.assertEqual(1, result["materialTransitions"])
            self.assertEqual(0, result["omittedMaterialTransitions"])
            self.assertEqual({"achievement": [], "gq": {"gqdata": 0}}, result["response"]["desc"])
            self.assertNotIn("do-not-copy", output.read_text())
            self.assertNotIn("private-quest", output.read_text())

    def test_skill_wrong_operation_is_rejected_before_writing_content(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            catalog = self.write(root, "catalog.json", {"transitions": {}})
            starter = self.write(root, "starter.json", {"characters": []})
            capture = self.write(root, "capture.json", {"request": {"plaintext": "Login?"}, "response": {"codec": "plain"}})
            with self.assertRaises(ValueError):
                extract_skills(catalog, capture, starter, root / "unused", root / "out.json", root / "fixture.json")
            self.assertFalse((root / "out.json").exists())

    def story_inputs(self, root):
        bundle = root / "text"
        bundle.write_bytes(b"current-resource-test-vector")
        rows = [{"stageId": stage, "stageType": 49, "chapter": 1 if stage < 490200 else 2,
                 "requireTicketCount_": 4} for stage in [490101, 490102, 490103, 490201]]
        tables = {"STAGE": rows, "ITEM": [], "STORY_CLEAR_REWARD": [],
                  "STORY_FIRST_CLEAR_REWARD": [{"stageId": stage, "rewardType": 3, "rewardValue": 0, "rewardQty": gold}
                    for stage, gold in [(490101, 25000), (490102, 65000), (490103, 85000)]],
                  "STORY_EXP": [{"stageId": stage, "heroExp": 478, "heroExpFirst": 2791}
                    for stage in [490101, 490102, 490103]]}
        for name, values in tables.items():
            self.write(root, name + ".json", {"m_Name": name, "values": values})
        info = {"ugi": {"capturedBalance": 999}, "themeInfo": [{"themeID": 1,
            "normalInfo": {"firstReward": [490101], "stageID": 490102},
            "ultimateInfo": {"firstReward": [], "stageID": 0}}]}
        capture = self.write(root, "wire.json", {"operations": {"GetStoryInfo": {"response": {"desc": info}}}})
        return bundle, capture

    def test_story_chapter_rewards_and_following_stage_come_from_current_tables(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            bundle, capture = self.story_inputs(root)
            extract_story(bundle, capture, root / "out.json", root, stage_ids=(490101, 490102, 490103))
            result = json.loads((root / "out.json").read_bytes())
            self.assertEqual([490102, 490103, 490201], [x["nextStageId"] for x in result["stages"]])
            self.assertEqual([25000, 65000, 85000], [x["firstRewards"][0]["minQuantity"] for x in result["stages"]])
            self.assertEqual([], result["info"]["themeInfo"][0]["normalInfo"]["firstReward"])
            self.assertNotIn("ugi", result["info"])

    def test_story_missing_item_metadata_cannot_generate_zero_stack_reward(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            bundle, capture = self.story_inputs(root)
            self.write(root, "STORY_FIRST_CLEAR_REWARD.json", {"m_Name": "STORY_FIRST_CLEAR_REWARD", "values": [
                {"stageId": 490101, "rewardType": 100, "rewardValue": 9999, "rewardQty": 1}]})
            with self.assertRaises(ValueError):
                extract_story(bundle, capture, root / "out.json", root)
            self.assertFalse((root / "out.json").exists())
