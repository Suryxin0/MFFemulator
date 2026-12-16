import copy
import importlib.util
import json
from pathlib import Path
import unittest

ROOT = Path(__file__).parents[1]
spec = importlib.util.spec_from_file_location("higher_extract", ROOT / "tools/extract_higher_growth_content.py")
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


class HigherGrowthExtractionTests(unittest.TestCase):
    def setUp(self):
        constants = {k: 1 for k in ["REQ_POTENTIAL_SEARCH_TIER", "REQ_POTENTIAL_SEARCH_LEVEL",
            "REQ_POTENTIAL_SEARCH_GRADE", "REQ_POTENTIAL_SEARCH_MASTERY", "REQ_POTENTIAL_SEARCH_GEAR",
            "REQ_INFINITY_UPGRADE_LEVEL", "REQ_INFINITY_UPGRADE_GEAR", "REQ_INFINITY_UPGRADE_LEVEL_TIER4",
            "REQ_INFINITY_UPGRADE_GEAR_TIER4", "REQ_INFINITY_UPGRADE_SKILL_TIER4"]}
        constants.update(FIRST_POTENTIAL_MAX_LEVEL=2, SECOND_POTENTIAL_MAX_LEVEL=4, THIRD_POTENTIAL_MAX_LEVEL=6)
        self.tables = {"GAME_CONFIG": constants, "ITEM": {"values": [{"itemID": 9, "itemType": 100}]},
            "HERO_LIST": {"values": [{"heroId": 88801, "groupId": 888, "tier": 2, "grade": 6,
                "uniformGroupId": 0, "isVisible": 1, "growType": 1, "statusId": 1, "limitLV": 60,
                "nextTierHeroId": 0, "nextTier": 0, "potential_awaken": 0, "skillIds": [11101], "heroMapId": 9}]},
            "HERO_POTENTIAL": {"list": [{"heroGroupID": 888, "potentialGrade": g, "potentialSearchProb": 100,
                "heroReqLevel": 60, "heroMaxLevel": 62, "probPoint": 1000, "price": 10,
                "heroMapExp": 100, "heroMapBonusExp": 120,
                "heroPotentialItemList": [{"potentialItem": 9, "potentialProb": 10}]} for g in range(1, 7)]},
            "HERO_STATUS": {"values": [{"StatusID": 1, "_Grade": {"value": 6}, "_Level": {"value": 60}, "_Exp": {"value": 1000}}]},
            "LEVELUP_MATERIAL_EXP": {"values": [{"growType": 1, "materialId": 9,
                "awakeningMaterialExp": 10, "awakening2ndMaterialExp": 20, "awakening3rdMaterialExp": 30}]}}
        fields = ["HERO_GROUP_ID", "REQ_COIN", "REQ_TIER"] + [f"MATERIAL_{kind}_{i}" for kind in ("ID", "QTY") for i in range(1, 6)]
        self.text = "\t".join(fields) + "\n" + "\t".join(map(str, [888, 12, 1, 9, 0, 0, 0, 0, 3, 0, 0, 0, 0]))

    def test_all_three_bands_new_group_material_type_and_cost_are_preserved(self):
        result = module.build(self.tables, self.text, "hash")
        self.assertEqual([1, 1, 2, 2, 3, 3], [result["potentials"][f"888:{g}"]["band"] for g in range(1, 7)])
        self.assertEqual(30, result["levelMaterials"]["3:1:9"])
        self.assertEqual(12, result["tiers"]["888:1"]["coin"])
        self.assertEqual(100, result["tiers"]["888:1"]["materials"][0]["type"])

    def test_incomplete_new_band_and_unrecognized_future_band_fail_before_export(self):
        for grade in (0, 7):
            tables = copy.deepcopy(self.tables); tables["HERO_POTENTIAL"]["list"][-1]["potentialGrade"] = grade
            with self.assertRaises(ValueError): module.build(tables, self.text, "hash")

    def test_duplicate_rows_and_bad_successor_are_not_silently_overwritten(self):
        tables = copy.deepcopy(self.tables); tables["HERO_POTENTIAL"]["list"].append(tables["HERO_POTENTIAL"]["list"][0])
        with self.assertRaises(ValueError): module.build(tables, self.text, "hash")
        tables = copy.deepcopy(self.tables); tables["HERO_LIST"]["values"][0]["nextTierHeroId"] = 999
        with self.assertRaises(ValueError): module.build(tables, self.text, "hash")

    def test_checked_in_current_catalog_has_complete_third_potential_and_level_thresholds(self):
        result = json.loads((ROOT / "content/12.4.1/higher-growth-content.json").read_text(encoding="utf8"))
        self.assertEqual("12.4.1", result["sourceVersion"])
        self.assertEqual([6, 12, 18], result["potentialLimits"])
        third = {int(key.split(":")[0]) for key, row in result["potentials"].items() if row["band"] == 3}
        self.assertIn(297, third)  # Added current-version hero, not an old whitelist.
        for group in third:
            self.assertEqual(list(range(13, 19)), [result["potentials"][f"{group}:{g}"]["grade"] for g in range(13, 19)])
        for row in result["heroes"].values():
            if row["visible"] and row["grade"] == 6 and row["group"] in third:
                for level in range(80, 90):
                    self.assertGreater(result["thresholds"][f"{row['status']}:6:{level}"], 0)
