import copy
import gzip
import importlib.util
import json
from pathlib import Path
import unittest


ROOT = Path(__file__).parents[1]
CONTENT = ROOT / "content/12.4.1"
spec = importlib.util.spec_from_file_location("uniform_extract", ROOT / "tools/extract_uniform_content.py")
extractor = importlib.util.module_from_spec(spec)
spec.loader.exec_module(extractor)


class UniformExtractionTests(unittest.TestCase):
    def test_catalog_agrees_with_independent_versioned_hero_and_item_tables(self):
        rules = json.loads((CONTENT / "uniform-content.json").read_bytes())
        heroes = json.loads((CONTENT / "higher-growth-content.json").read_bytes())
        with gzip.open(CONTENT / "item-index.json.gz", "rt", encoding="utf-8") as stream:
            index = json.load(stream)
        self.assertEqual("12.4.1", rules["sourceVersion"])
        self.assertEqual(heroes["bundleSha256"], rules["bundleSha256"])
        self.assertEqual(index["source"]["bundle_sha256"], rules["bundleSha256"])
        owners = {(r["uniform"], r["group"]) for r in heroes["heroes"].values()}
        items = {r["item_id"]: r for r in index["items"]}
        for key, upgrade in rules["upgrades"].items():
            self.assertEqual(int(key), upgrade["group"] * 10 + upgrade["grade"])
            self.assertIn((upgrade["group"], upgrade["heroGroup"]), owners)
            self.assertEqual(700, items[upgrade["group"]]["item_type"])
            for material in upgrade["materials"]:
                if material["count"]:
                    self.assertIn(material["id"], items)
        for key, chip in rules["consumables"].items():
            current = items[int(key)]
            self.assertEqual((current["item_type"], current["use_value"]), (chip["type"], chip["value"]))

    def test_build_follows_new_group_and_pool_without_legacy_counts(self):
        source = tiny_source()
        result = extractor.build(source, "test")
        self.assertEqual(6, len(result["upgrades"]))
        self.assertEqual(12345, result["upgrades"][701]["coin"])
        self.assertEqual({123: [{"id": 124, "ability": 6, "min": 5, "max": 9, "weight": 10000}]},
                         result["optionPools"])

    def test_invalid_relationships_are_not_silently_ignored(self):
        source = tiny_source()
        variants = [
            ("multiple heroes", lambda ts: ts["HERO_LIST"]["values"].append({"groupId": 2, "uniformGroupId": 70})),
            ("material dependency", lambda ts: ts["UNIFORM_UPGRADE"]["values"][0]["material"].__setitem__(0, 999)),
            ("invalid uniform option pool", lambda ts: ts["RANDOM_OPTION"]["values"][0].__setitem__("prob", 9999)),
            ("incomplete uniform ability bonus", lambda ts: ts["UNIFORM_RANDOM_OPTION"]["keys"].pop()),
        ]
        for message, mutate in variants:
            with self.subTest(message=message):
                trial = copy.deepcopy(source)
                mutate(trial)
                if message == "multiple heroes":
                    trial["HERO_LIST"]["keys"].append(2)
                if message == "incomplete uniform ability bonus":
                    trial["UNIFORM_RANDOM_OPTION"]["values"].pop()
                with self.assertRaisesRegex(ValueError, message):
                    extractor.build(trial, "test")


def tiny_source():
    return {
        "ITEM": {"keys": [70, 80, 81, 82, 83, 84, 85], "values": [
            {"itemID": item, "itemType": kind, "useValue": 100 if kind == 303 else 3}
            for item, kind in zip([70, 80, 81, 82, 83, 84, 85], [700, 600, 303, 317, 318, 334, 335])
        ]},
        "HERO_LIST": {"keys": [1], "values": [{"groupId": 1, "uniformGroupId": 70}]},
        "UNIFORM": {"keys": [70, 20070, 30070, 40070, 50070, 60070], "values": [{}] * 6},
        "UNIFORM_UPGRADE": {"keys": list(range(701, 707)), "values": [
            {"grade": g, "upgradeCost": 12345 if g < 6 else 0, "upgradeExp": 200 if g < 6 else 0,
             "requiredItemId": 70 if g < 6 else 0, "optionNum": g - 1,
             "optionGroupId": 123 if g > 1 else 0, "optionChangeCost": 300 if g > 1 else 0,
             "material": [80 if g < 6 else 0, 0, 0, 0, 0],
             "materialQty": [2 if g < 6 else 0, 0, 0, 0, 0]} for g in range(1, 7)
        ]},
        "RANDOM_OPTION": {"keys": [123], "counts": [1],
                          "values": [{"id": 124, "type": 6, "min": 5, "max": 9, "prob": 10000}]},
        "UNIFORM_RANDOM_OPTION": {"keys": [96 + g for g in range(1, 7)], "values": [0., 1., 2., 3., 4., 5.]},
        "UNIFORM_SYNERGY": {"keys": [], "values": []},
        "GAME_CONFIG": {"UNIFORM_SYNERGY_SALE": 0, "UNIFORM_TOKEN_ITEMID": 80},
    }
