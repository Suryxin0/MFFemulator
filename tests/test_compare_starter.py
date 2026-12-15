import json
import unittest

from tools.compare_starter import TEMPLATE, compare


class StarterComparisonTests(unittest.TestCase):
    def report(self, document):
        return compare(json.dumps(document).encode(), json.loads(TEMPLATE.read_bytes()), "12.4.1")

    def test_e15_ui_slots_do_not_override_inventory_or_mail_rewards(self):
        evidence = TEMPLATE.parents[2] / "research/starter-observation-12.4.1.json"
        report = self.report(json.loads(evidence.read_bytes()))
        self.assertEqual({}, report["different"])
        self.assertEqual(["occupiedSlots"], report["withoutBaseline"])
        self.assertIn("itemCount", report["unobserved"])
        self.assertIn("items", report["unobserved"])
        self.assertIn("clearTickets", report["matched"])
        self.assertEqual(0, report["observed"]["cash"])
        self.assertNotIn("attendance", report["observed"])

    def test_conflicting_summaries_and_mislabeled_versions_are_rejected_offline(self):
        with self.assertRaises(ValueError):
            self.report({"clientVersion": "12.2.0", "observed": {"cash": 0}})
        for values in ({"heroLevels": [60], "heroCount": 2},
                       {"items": [], "clearTickets": 200},
                       {"nameChangeTicketPresent": "PRIVATE"}):
            with self.subTest(keys=list(values)), self.assertRaises(ValueError):
                self.report({"observed": values})

    def test_partial_observation_keeps_zero_and_marks_missing_values(self):
        report = self.report({"observed": {"gcoin": 0, "ge": 123, "cash": 0}})
        self.assertEqual({"ge": {"baseline": 340, "sample": 123}}, report["different"])
        self.assertNotIn("gcoin", report["unobserved"])
        self.assertIn("gcashFree", report["unobserved"])
        self.assertIn("items", report["unobserved"])

    def test_offline_state_uses_login_and_excludes_private_values(self):
        response = {"err": 0, "desc": {
            "accountInfo": {"sLv": 1, "nick": "PRIVATE", "uID": 9999999},
            "inventory": [{"id": 2001, "type": 301, "qty": 200, "isn": 9999999}],
            "heroList": [{"id": 1, "lv": 60, "exp": 0, "note": "PRIVATE"}],
        }}
        report = self.report({"operations": {
            "Login": {"response": response},
            "SyncData": {"response": {"desc": {"inventory": []}}},
            "PreLogin": {"response": {"desc": {"token": "PRIVATE"}}},
        }})
        self.assertEqual([[2001, 301, 200]], report["observed"]["items"])
        self.assertEqual(1, report["observed"]["heroCount"])
        self.assertNotIn("PRIVATE", json.dumps(report))
        self.assertNotIn("9999999", json.dumps(report["observed"]))

    def test_login_ignores_item_order_but_preserves_duplicate_entries(self):
        items = [{"id": 2, "type": 1, "qty": 10}, {"id": 1, "type": 1, "qty": 1}]
        def read(rows):
            return self.report({"desc": {"inventory": rows, "tutorials": []}})["observed"]
        self.assertEqual(read(items), read(items[::-1]))
        self.assertEqual(3, read(items + items[:1])["itemCount"])

    def test_incomplete_or_unrelated_inputs_do_not_become_evidence(self):
        for sample in ({"observed": {"cash": True}}, {"observed": {"ge": "PRIVATE"}},
                       {"desc": {"inventory": []}}, {"err": 1, "desc": {"tutorials": []}},
                       {"observed": {"heroes": [], "heroCount": 6}},
                       {"observed": {"items": [{"id": 1}]}}):
            with self.subTest(keys=list(sample)), self.assertRaises(ValueError):
                self.report(sample)
