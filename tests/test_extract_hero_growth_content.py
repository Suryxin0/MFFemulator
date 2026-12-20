import copy
import unittest

from tools.extract_hero_growth_content import build


class HeroGrowthExtractionTests(unittest.TestCase):
    @staticmethod
    def tables(group=301):
        heroes = [{"groupId": group, "heroId": group * 100 + grade, "isVisible": 1, "uniformGroupId": 0,
                   "grade": grade, "tier": 1, "statusId": 1, "heroMapId": 1000000 + group,
                   "heroMapCount": 5 if grade == 1 else 10, "heroMapRefundCount": 8,
                   "limitLV": 40, "evolvePrice": 21000,
                   "skillIds": [100130101, 100130201, 0]} for grade in range(1, 7)]
        equipment = [{"heroGroupId": group, "equipType": slot, "equipRank": 0, "autoLevelUp": 0,
                      "equipLevel": 0, "optionGroup": 0, "id": group * 10000 + slot * 100}
                     for slot in range(1, 5)]
        return {"HERO_LIST": {"values": heroes}, "HERO_EQUIPMENT": {"values": equipment},
                "HERO_AWAKENING": {"values": [{"heroGroupId": group, "awakeningLevel": 1, "cost": 11000,
                    "heroMapId": 1000000 + group, "heroMapCount": 0, "awakeningItemId": 1020004, "awakeningItemCount": 15}]},
                "ITEM": {"values": [{"itemID": 1000000 + group, "itemType": 100},
                                    {"itemID": 1020004, "itemType": 102}, {"itemID": 3001, "itemType": 302, "useValue": 550}]},
                "AGENT_LV_GROW": {"list": [{"tier": 1, "grade": 1, "growLv": 0}]},
                "AGENT_LV_GROW_EXP": {"list": [{"growLv": 1, "maxExp": "2100"}]},
                "HERO_STATUS": {"values": [{"StatusID": 1, "_Grade": {"value": grade},
                    "_Level": {"value": level}, "_Exp": {"value": 100 + level}}
                    for grade in range(1, 7) for level in range(1, 60)]}, "RANDOM_OPTION": {"values": []}}

    def test_new_group_and_current_costs_are_not_limited_by_legacy_counts(self):
        result = build(self.tables(), "current-bundle")
        self.assertEqual(["301"], list(result["summons"]))
        self.assertEqual(6, len(result["ranks"]))
        self.assertEqual(21000, result["ranks"]["30102"]["coinCost"])
        self.assertEqual(102, result["masteries"]["301:1"]["materialType"])
        self.assertEqual(550, result["chips"]["3001"])
        self.assertEqual("current-bundle", result["bundleSha256"])

    def test_seed_uses_current_skills_equipment_and_has_no_player_progress(self):
        hero = build(self.tables(), "hash")["summons"]["301"]["hero"]
        self.assertEqual(1, hero["lv"])
        self.assertEqual(0, hero["exp"])
        self.assertEqual([100130101, 100130201], hero["skill"])
        self.assertEqual(3010100, hero["equipments"][0]["id"])
        self.assertEqual("", hero["equipments"][0]["opt"])

    def test_native_tier_summons_keep_current_costs_and_use_separate_growth_tables(self):
        tables = self.tables()
        for group, tier, quantity, exp in [(302, 2, 10, 735), (303, 3, 20, 1470)]:
            native = self.tables(group)
            for row in native["HERO_LIST"]["values"]:
                row["tier"] = tier
                row["heroMapCount"] = quantity
                row["heroMapRefundCount"] = 4 * tier
            for name in ["HERO_LIST", "HERO_EQUIPMENT", "HERO_AWAKENING"]:
                tables[name]["values"].extend(native[name]["values"])
            tables["ITEM"]["values"].append(native["ITEM"]["values"][0])
            tables["AGENT_LV_GROW"]["list"].append({"tier": tier, "grade": 1, "growLv": exp})

        result = build(tables, "hash")
        for group, tier, quantity, exp in [(302, 2, 10, 735), (303, 3, 20, 1470)]:
            summon = result["summons"][str(group)]
            self.assertEqual(tier, summon["nativeTier"])
            self.assertEqual(quantity, summon["quantity"])
            self.assertEqual(4 * tier, summon["refundQuantity"])
            self.assertEqual(group * 100 + 1, summon["hero"]["id"])
            self.assertEqual(exp, result["agentGrowth"][f"{tier}:1"])
        self.assertEqual({301}, {row["heroGroupId"] for row in result["ranks"].values()})
        self.assertEqual({301}, {row["heroGroupId"] for row in result["automaticEquipment"].values()})
        self.assertEqual({"301:1"}, set(result["masteries"]))

    def test_changed_thresholds_fail_offline_instead_of_using_old_exp(self):
        tables = self.tables()
        tables["HERO_STATUS"]["values"][0]["_Exp"]["value"] += 1
        with self.assertRaisesRegex(ValueError, "EXP"):
            build(tables, "hash")

    def test_ambiguous_initial_equipment_is_detected_before_public_content_is_written(self):
        tables = self.tables()
        tables["HERO_EQUIPMENT"]["values"].append(copy.deepcopy(tables["HERO_EQUIPMENT"]["values"][0]))
        with self.assertRaisesRegex(ValueError, "equipment"):
            build(tables, "hash")
