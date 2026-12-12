"""Extract startup response shapes and replace captured identity/session fields."""

import argparse
import copy
import hashlib
import json
from pathlib import Path


def extract(source_path: Path, version_path: Path, output_path: Path) -> None:
    source_bytes = source_path.read_bytes()
    operations = json.loads(source_bytes)["operations"]
    responses = {
        name: copy.deepcopy(operations[name]["response"])
        for name in ["PreLogin", "CheckAccount", "IamAlive"]
    }
    # Known writable domains have one owner in the database. Remaining fields
    # are explicitly a legacy compatibility baseline until their modules migrate.
    owned = {"accountInfo", "ugi", "heroList", "inventory", "tutorials",
             "introTutorialSkip", "afterTutorialBranch", "maxis", "stagePlayInfo", "cardContents"}
    for name in ["Login", "Login2"]:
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
    version_bytes = version_path.read_bytes()
    version_document = json.loads(version_bytes)
    if "responseJson" in version_document:
        version_document = json.loads(version_document["responseJson"])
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
            "requestBody": "platform=0&ver=12.4.1",
            "evidence": "E11",
        },
        "verification": "Legacy shapes with 12.4.1 static handshake evidence. Client acceptance pending.",
        "transformations": [
            "Account identity and tokens are projected at request time.",
            "Historical notice entries are replaced with an empty list.",
            "Response now is projected from the real clock.",
            "Login/Login2 owned domains are projected from account state.",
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
    parser.add_argument("--output", required=True, type=Path)
    arguments = parser.parse_args()
    extract(arguments.source, arguments.version_response, arguments.output)
