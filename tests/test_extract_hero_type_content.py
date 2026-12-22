import copy
import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location("type_extract", Path(__file__).parents[1] / "tools/extract_hero_type_content.py")
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


class HeroTypeExtractionTests(unittest.TestCase):
    def tables(self):
        keys = ["UNLOCK_TYPEKIT_STAGE", "UNLOCK_ISO8_STAGE", "UNLOCK_URU_STAGE", "UNLOCK_PRIVATE_STAGE",
                "UNLOCK_SPECIAL_GEAR_STAGE", "ATTR_ENCHANT_UNLOCK_LEVEL", "ATTR_ENCHANT_UNLOCK_POTENTIAL"]
        return {"GAME_CONFIG": dict(zip(keys, [540301, 540103, 540104, 540402, 540205, 60, 1])),
                "CONVERT": {"values": []},
                "ITEM": {"values": [{"itemID": 71, "itemType": 120, "useValue": 0},
                                    {"itemID": 7777, "itemType": 321, "useValue": 6}]},
                "HERO_LIST": {"values": [{"heroId": 9001, "synastryGroupId": 23, "isVisible": 1}]},
                "ATTRIBUTE_ENCHANT": {"values": [{"id": 1, "groupId": 23, "grade": 1,
                    "price": 4567, "prob": 1000000, "requireItemList": [{"type": 100, "value": 71, "qty": 8}]}]}}

    def test_current_new_hero_ticket_and_cost_are_extracted_without_legacy_whitelists(self):
        result = module.build(self.tables(), "hash")
        self.assertEqual(23, result["heroes"]["9001"])
        self.assertEqual(6, result["tickets"]["7777"])
        self.assertEqual(4567, result["rules"]["23:1"]["coin"])
        self.assertEqual(540402, result["unlockConditions"]["UNLOCK_PRIVATE_STAGE"])

    def test_ambiguous_material_shape_and_duplicate_edges_fail_before_export(self):
        tables = self.tables()
        row = tables["ATTRIBUTE_ENCHANT"]["values"][0]
        row["requireItemList"].append(copy.deepcopy(row["requireItemList"][0]))
        with self.assertRaises(ValueError): module.build(tables, "hash")
        tables = self.tables()
        tables["ATTRIBUTE_ENCHANT"]["values"].append(copy.deepcopy(tables["ATTRIBUTE_ENCHANT"]["values"][0]))
        with self.assertRaises(ValueError): module.build(tables, "hash")

    def test_conversion_recipes_keep_target_item_and_cost_fields(self):
        tables = self.tables()
        tables["ITEM"]["values"][0].update(grade=1, maxStackCount=999)
        tables["ITEM"]["values"].append({"itemID": 72, "itemType": 120, "grade": 2, "maxStackCount": 999})
        recipe = {"id": 17, "type": 1, "category": 3, "priceType": 2, "priceValue": 12345,
                  "materialId": 71, "materialValue": 5, "resultId": 72, "resultValue": 1}
        tables["CONVERT"]["values"].append(recipe)
        result = module.build(tables, "hash")
        self.assertEqual(1, result["materialRecipeRevision"])
        self.assertEqual({"mode": 1, "category": 3, "materialId": 71, "required": 5, "itemType": 120,
                          "resultId": 72, "quantity": 1, "maxStack": 999, "gold": 12345},
                         result["materialRecipes"][0])
        tables["CONVERT"]["values"].append(copy.deepcopy(recipe))
        with self.assertRaises(ValueError): module.build(tables, "hash")
