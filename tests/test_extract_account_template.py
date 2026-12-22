import copy
import json
from pathlib import Path
import tempfile
import unittest

from tools.extract_starter_template import extract


class AccountTemplateExtractionTests(unittest.TestCase):
    def test_agent_progress_is_preserved_from_its_own_starter_or_import_source(self):
        for progressed in (False, True):
            with self.subTest(progressed=progressed), tempfile.TemporaryDirectory() as directory:
                root = Path(directory)
                value = self.sample()
                value["profile"]["tutorial_completed"] = True
                agent = {"agge": 7560 if not progressed else 9999, "aggl": 4, "custom": {"unknown": None}}
                value["operations"]["Login"]["response"]["desc"]["aro"] = agent
                source = root / "source.json"
                source.write_text(json.dumps(value), encoding="utf-8")
                extract(source, root / "out.json", allow_progressed=progressed)
                result = json.loads((root / "out.json").read_bytes())
                actual = json.loads(next(x["valueJson"] for x in result["progress"] if x["name"] == "aro"))
                self.assertEqual(agent, actual)

    def sample(self):
        return {"clientVersion": "12.4.1", "profile": {"tutorial_completed": False},
                "operations": {"Login": {"response": {"desc": {
                    "heroList": [{"id": 7, "lv": 80, "exp": 9}],
                    "inventory": [{"isn": 12345, "id": 8, "type": 306, "qty": 2}],
                    "accountInfo": {"nick": "original", "friendshipPoint": 70},
                    "ugi": {"gcoin": 90, "gcashFree": 3, "gcashPay": 2, "gbp": 80, "ge": 12, "gmaxE": 40},
                    "tutorials": [], "introTutorialSkip": 2, "afterTutorialBranch": 1,
                    "maxis": 750, "stagePlayInfo": {"stageClearInfo": [1]},
                }}}, "Login2": {"response": {"desc": {"cardContents": {}}}}}}

    def test_progressed_import_preserves_resources_and_instance_references(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            source = root / "source.json"
            source.write_text(json.dumps(self.sample()), encoding="utf-8")
            with self.assertRaises(ValueError):
                extract(source, root / "starter.json")
            extract(source, root / "account.json", allow_progressed=True)
            result = json.loads((root / "account.json").read_bytes())
            self.assertEqual("imported-12.4.1-account-v2", result["id"])
            self.assertEqual(12345, result["items"][0]["instanceId"])
            self.assertEqual(80, result["characters"][0]["level"])
            profile = json.loads(next(x["valueJson"] for x in result["progress"] if x["name"] == "accountInfo"))
            self.assertEqual(70, profile["friendshipPoint"])
            self.assertNotIn("nick", profile)
            self.assertEqual(0, profile["guID"])

    def test_starter_gets_local_item_serials_without_changing_source(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            sample = copy.deepcopy(self.sample())
            sample["profile"]["tutorial_completed"] = True
            source = root / "source.json"
            original = json.dumps(sample)
            source.write_text(original, encoding="utf-8")
            extract(source, root / "starter.json")
            result = json.loads((root / "starter.json").read_bytes())
            self.assertEqual(1, result["items"][0]["instanceId"])
            self.assertEqual(original, source.read_text(encoding="utf-8"))

    def test_progressed_import_keeps_epic_and_popup_state_including_explicit_empty_lists(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            sample = self.sample()
            sample["profile"]["tutorial_completed"] = True
            epic = {"isEnableEpicQuest": 1, "eqList": [
                {"eqi": 9999999, "eqgi": 1, "eqv": "0", "futureField": None}
            ]}
            login = sample["operations"]["Login"]["response"]["desc"]
            login2 = sample["operations"]["Login2"]["response"]["desc"]
            login.update(eqInfo=epic, eqcrList=[], growthMissionInfo={"popUpCount": 1})
            academy = {"gaList": [], "accScore": 9, "nextRewardMissioID": 202, "extension": None}
            next_day = {"missionIDInfo": [], "resetTime": 1797354141, "extension": [7]}
            login["sagInfo"] = academy
            login2.update(eqInfo={"eqList": []}, guideTipPopUpList=[602], guideTipRewardList=[],
                          lobbyThemeIDList=[18001, 18005], currentLobbyThemeID=18005,
                          userNextDayMissionInfo=next_day)
            source = root / "source.json"
            source.write_text(json.dumps(sample), encoding="utf-8")
            for progressed in (True, False):
                output = root / f"{progressed}.json"
                extract(source, output, allow_progressed=progressed)
                result = json.loads(output.read_bytes())
                fields = {row["name"]: json.loads(row["valueJson"]) for row in result["progress"]}
                if progressed:
                    self.assertEqual(epic, fields["eqInfo"])
                    self.assertEqual([], fields["eqcrList"])
                    self.assertEqual({"popUpCount": 1}, fields["growthMissionInfo"])
                    self.assertEqual([602], fields["guideTipPopUpList"])
                    self.assertEqual([], fields["guideTipRewardList"])
                    self.assertEqual(academy, fields["sagInfo"])
                    self.assertEqual(next_day, fields["userNextDayMissionInfo"])
                    self.assertEqual([18001, 18005], fields["lobbyThemeIDList"])
                    self.assertEqual(18005, fields["currentLobbyThemeID"])
                else:
                    self.assertFalse(fields.keys() & {"eqInfo", "growthMissionInfo", "guideTipPopUpList", "sagInfo",
                                                      "userNextDayMissionInfo"})
                self.assertNotIn("eqcpList", fields)
