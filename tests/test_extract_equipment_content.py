import copy
import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location("equipment_extract", Path(__file__).parents[1] / "tools/extract_equipment_content.py")
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


class EquipmentExtractionTests(unittest.TestCase):
    def tables(self):
        rows = []
        for rank in range(3):
            rows.append({"id": 900000 + rank, "heroGroupId": 777, "equipType": 1, "equipRank": rank,
                         "equipLevel": rank, "optionGroup": 100 if rank == 1 else 0,
                         "optionChangePrice": 987, "unlockURUSlot": 0, "listMaterial": [],
                         "autoLevelUp": int(rank != 0), "rankUpPrice": 0, "rankUpCashPrice": 0})
        return {"GAME_CONFIG": {"ActiveEnchantPointMinRank": 16, "EquipOptionConsecutiveChangeCount": 10},
                "HERO_EQUIPMENT": {"values": rows}, "HERO_EQUIPMENT_POINT": {"list": []},
                "ITEM": {"values": []}, "RANDOM_OPTION": {"values": [
                    {"id": 101, "type": 7, "min": 19, "max": 20, "prob": 10000}]}}

    def test_new_groups_and_current_values_are_not_limited_by_old_catalog(self):
        result = module.build(self.tables(), "source-hash")
        self.assertEqual(777, result["equipment"]["900001"]["group"])
        self.assertEqual(987, result["equipment"]["900001"]["optionChangePrice"])
        self.assertEqual(19, result["options"]["100"][0]["minimum"])

    def test_missing_predecessors_and_duplicate_ids_are_rejected_during_extraction(self):
        tables = self.tables()
        tables["HERO_EQUIPMENT"]["values"].pop(0)
        with self.assertRaises(ValueError): module.build(tables, "hash")
        tables = self.tables()
        tables["HERO_EQUIPMENT"]["values"].append(copy.deepcopy(tables["HERO_EQUIPMENT"]["values"][0]))
        with self.assertRaises(ValueError): module.build(tables, "hash")

    def test_missing_option_probabilities_do_not_become_invented_defaults(self):
        tables = self.tables()
        tables["RANDOM_OPTION"]["values"][0]["prob"] = 9999
        with self.assertRaises(ValueError): module.build(tables, "hash")
