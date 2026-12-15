"""Extract startup response shapes and replace captured identity/session fields."""

import argparse
import copy
import hashlib
import json
from pathlib import Path


def extract(source_path: Path, version_path: Path, achievement_path: Path, output_path: Path,
            version_evidence: str = "E13") -> None:
    source_bytes = source_path.read_bytes()
    operations = json.loads(source_bytes)["operations"]
    responses = {
        name: copy.deepcopy(operations[name]["response"])
        for name in ["PreLogin", "CheckAccount", "IamAlive", "ChangeNMSCommonLog"]
    }
    # Known writable domains have one owner in the database. Remaining fields
    # are explicitly a legacy compatibility baseline until their modules migrate.
    owned = {"accountInfo", "ugi", "heroList", "inventory", "tutorials",
             "introTutorialSkip", "afterTutorialBranch", "maxis", "stagePlayInfo", "cardContents"}
    for name in ["Login", "Login2", "SyncData", "AttendanceInfo", "ViewEnhancedHeroRank"]:
        response = copy.deepcopy(operations[name]["response"])
        desc = response["desc"]
        for field in owned:
            desc.pop(field, None)
        for field in ["guID", "lastReqJoinGuID", "buddyCnt", "reqBuddy", "totalGuildExp", "cntAlliPt", "unreadMailCount"]:
            if field in desc:
                desc[field] = 0
        if "isAllianceAttend" in desc:
            desc["isAllianceAttend"] = False
        for field in ["pll", "plnat", "fpi", "dpc", "itemInPost", "goodsInPost", "readNotice"]:
            if field in desc:
                desc[field] = []
        if "forumCharacterID" in desc:
            desc["forumCharacterID"] = ""
        if "ertWinnerUserNickName" in desc:
            desc["ertWinnerUserNickName"] = ""
        if "ertUserCheerUpInfo" in desc:
            desc["ertUserCheerUpInfo"]["uID"] = 0
            desc["ertUserCheerUpInfo"]["userMatchCheerUpInfo"] = []
            desc["ertUserCheerUpInfo"]["cheerUpRewardMatchList"] = []
        if "ertOperateInfo" in desc:
            desc["ertOperateInfo"]["seasonWinnerUID"] = 0
        responses[name] = response
    # E14 supplies the GetAchievementList response field names. Values come
    # from the same tutorial-complete guest baseline used by Login.
    login = operations["Login"]["response"]["desc"]
    achievement_bytes = achievement_path.read_bytes()
    achievement_capture = json.loads(achievement_bytes)
    if achievement_capture["request"]["plaintext"].split("?", 1)[0] != "GetAchievementList":
        raise ValueError("Achievement shape evidence must contain GetAchievementList.")
    achievement_fields = json.loads(achievement_capture["response"]["plaintext"])["desc"]
    responses["GetAchievementList"] = {
        "err": 0,
        "now": 0,
        "desc": {
            field: copy.deepcopy(login[field])
            for field in ["applyStoryMode", "achievement", "unreadMailCount", "mql",
                          "probVersion", "eqInfo", "cntAlliPt", "nslc", "aro",
                          "shadowLandOpenYN", "shadowLandChallengeOpenYN",
                          "webShopQuickLink", "webShopLink", "teamBattleArenaOpenYN",
                          "warZoneOpenYN"]
        },
    }
    responses["GetAchievementList"]["desc"]["unreadMailCount"] = 0
    responses["GetAchievementList"]["desc"]["cntAlliPt"] = 0
    if not responses["GetAchievementList"]["desc"].keys() <= achievement_fields.keys():
        raise ValueError("Generated achievement fields differ from the captured response shape.")
    version_bytes = version_path.read_bytes()
    version_document = json.loads(version_bytes)
    version_request_body = version_document.get("request_body")
    if "responseJson" in version_document:
        version_document = json.loads(version_document["responseJson"])
    if not isinstance(version_document.get("desc", {}).get("ver"), list) or not version_document["desc"]["ver"]:
        raise ValueError("GetVersion requires a nonempty asset manifest for client startup.")
    responses["GetVersion"] = version_document
    for response in responses.values():
        response["now"] = 0
    prelogin = responses["PreLogin"]["desc"]
    for field in ["uID", "sessID", "cID", "nick", "apkToken", "tek"]:
        del prelogin[field]
    prelogin["notice"] = []
    result = {
        "sourceClientVersion": "12.2.0",
        "targetClientVersion": "12.4.1",
        "sourceSha256": hashlib.sha256(source_bytes).hexdigest(),
        "versionResponse": {
            "clientVersion": "12.4.1",
            "sourceSha256": hashlib.sha256(version_bytes).hexdigest(),
            "requestBody": version_request_body,
            "evidence": version_evidence,
        },
        "achievementResponseShape": {
            "evidence": "E14",
            "sourceFile": achievement_path.name,
            "sourceSha256": hashlib.sha256(achievement_bytes).hexdigest(),
            "values": "Tutorial-complete guest Login baseline with database-owned resources projected at request time.",
        },
        "verification": "12.4.1 home, roster and hero details accepted in local client. Gameplay and remaining legacy modules pending.",
        "transformations": [
            "Account identity and tokens are projected at request time.",
            "Historical notice entries are replaced with an empty list.",
            "Response now is projected from the real clock.",
            "Login and startup refresh owned domains are projected from account state.",
            "Captured social identities, forum identity, notice history and mail hints are cleared.",
            "Other unported module/calendar fields retain the legacy captured baseline.",
        ],
        "responses": responses,
    }
    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", required=True, type=Path)
    parser.add_argument("--version-response", required=True, type=Path)
    parser.add_argument("--achievement-response", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--version-evidence", default="E13")
    arguments = parser.parse_args()
    extract(arguments.source, arguments.version_response, arguments.achievement_response, arguments.output,
            arguments.version_evidence)
