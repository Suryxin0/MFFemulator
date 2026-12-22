"""Extract domain-oriented starter state from the existing local guest evidence."""

import argparse
import copy
import gzip
import hashlib
import json
from pathlib import Path


def extract(source_path: Path, output_path: Path, allow_progressed: bool = False,
            sync_path: Path | None = None, collection_path: Path | None = None) -> None:
    source_bytes = source_path.read_bytes()
    source = json.loads(source_bytes)
    source_version = source.get("clientVersion", "12.2.0")
    if not allow_progressed and source.get("profile", {}).get("tutorial_completed") is not True:
        raise ValueError("Source must identify a tutorial-completed account")
    login = source["operations"]["Login"]["response"]["desc"]

    characters = []
    for captured in login["heroList"]:
        details = dict(captured)
        character_id = details.pop("id")
        level = details.pop("lv")
        experience = details.pop("exp")
        characters.append({
            "characterId": character_id,
            "level": level,
            "experience": experience,
            "detailsJson": json.dumps(details, ensure_ascii=False, separators=(",", ":")),
        })

    items = []
    for local_index, captured in enumerate(login["inventory"], 1):
        details = dict(captured)
        instance_id = details.pop("isn")
        if source_version == "12.4.1" and not allow_progressed:
            # These starter consumables have no instance references elsewhere.
            # Local accounts use their own account-scoped serials.
            instance_id = local_index
        item_id = details.pop("id")
        item_type = details.pop("type")
        quantity = details.pop("qty")
        items.append({
            "instanceId": instance_id,
            "itemId": item_id,
            "itemType": item_type,
            "quantity": quantity,
            "detailsJson": json.dumps(details, ensure_ascii=False, separators=(",", ":")),
        })

    login2 = source["operations"]["Login2"]["response"]["desc"]
    account_info = copy.deepcopy(login["accountInfo"])
    account_info.pop("nick")
    cleared_fields = ["guID", "earningBuddyPoint", "deleteBuddyCount", "gSTime"]
    if not allow_progressed:
        cleared_fields.append("friendshipPoint")
    for field in cleared_fields:
        account_info[field] = 0
    for field in ["llTime", "regTime", "eCTime", "lastDeleteBuddyTime", "lastEarningTimeOfBuddyPoint"]:
        account_info[field] = 0
    ugi = {name: value for name, value in login["ugi"].items()
           if name not in ["gcoin", "gcashFree", "gcashPay", "gbp", "ge", "gmaxE"]}
    ugi["geCTime"] = 0
    ugi["gbplrt"] = 0

    # Only established clock anchors are initialized at runtime. Other captured
    # time fields remain version-scoped evidence pending semantic verification.
    resources = ["gcoin", "gcashFree", "gcashPay", "gbp", "ge", "gmaxE"]
    progress_names = ["tutorials", "introTutorialSkip", "afterTutorialBranch", "maxis", "stagePlayInfo"]
    progress = {name: login[name] for name in progress_names}
    progress.update(accountInfo=account_info, ugi=ugi, cardContents=login2["cardContents"])
    if "aro" in login:
        progress["aro"] = copy.deepcopy(login["aro"])
    # An explicit empty array is authoritative. An absent field is not enough
    # to infer ownership, particularly for imported accounts.
    if "costumeInfo" in login:
        costumes = login["costumeInfo"]
        if not isinstance(costumes, list) or any(not isinstance(row, dict) for row in costumes):
            raise ValueError("Login costumeInfo must be an array of uniform records")
        progress["costumeInfo"] = copy.deepcopy(costumes)
    if allow_progressed:
        for key in ("guPenalty", "alliMemGrade", "gLv", "bstate"):
            if key in account_info:
                account_info[key] = 0
        if "imgURL" in account_info:
            account_info["imgURL"] = ""
        if "vip" in login and (
            not isinstance(login["vip"], dict)
            or any(type(login["vip"].get(key)) is not int for key in ("level", "current", "next"))
        ):
            raise ValueError("Login VIP does not have the captured level and experience shape")
        for name, response, expected_type in (
            ("eqInfo", login if "eqInfo" in login else login2, dict),
            ("eqcpList", login, list),
            ("eqcrList", login, list),
            ("eqsrList", login, list),
            ("repIconList", login, list),
            ("growthMissionInfo", login, dict),
            ("guideTipPopUpList", login2, list),
            ("guideTipRewardList", login2, list),
            ("sagInfo", login, dict),
            ("userNextDayMissionInfo", login2, dict),
            ("lobbyThemeIDList", login2, list),
            ("currentLobbyThemeID", login2, int),
            ("vip", login, dict),
            ("CCInfo", login, dict),
            ("swordContents", login2, dict),
            ("ccList", login, list),
            ("ccLimitIDList", login, list),
            ("dispatchChapterList", login, list),
            ("userEmblemInfo", login, dict),
            ("userTeamBuffInfo", login, dict),
            ("squadCollectionInfo", login, list),
            ("achievementList", login, dict),
            ("dynamicStoryInfo", login, dict),
            ("termServiceList", login, list),
            ("fInfo", login, dict),
            ("ctpAwakenConfirmationPoint", login2, int),
            ("isFirstPurchasePriceCostume", login2, int),
        ):
            if name not in response:
                continue
            value = response[name]
            if not isinstance(value, expected_type):
                raise ValueError(f"{name} has an unexpected snapshot shape")
            if name == "eqInfo" and not isinstance(value.get("eqList"), list):
                raise ValueError("eqInfo must contain the captured eqList")
            progress[name] = copy.deepcopy(value)
        if "fInfo" in progress and type(login.get("nextMidnight")) is int:
            progress["dimensionContributionWindow"] = login["nextMidnight"]
            progress["dimensionRerollWindow"] = login["nextMidnight"]
        if "cinematicRewardList" in login["stagePlayInfo"] and type(login.get("nextMidnight")) is int:
            progress["cinematicBattleRewardDay"] = login["nextMidnight"]
        if "cRList" in login:
            progress["stageCollection"] = {"claimed": login["cRList"]}
        if "highestStepList" in login2:
            progress["hiddenStoryHighestStep"] = {
                str(row["chapter"]): row["highestStep"] for row in login2["highestStepList"]
            }
        if isinstance(login.get("stats"), list) and len(login["stats"]) == 12:
            progress["iso8Stats"] = login["stats"]
        if "themeList" in login2 and "currThemeID" in login2:
            themes = [int(value) for value in login2["themeList"].split(",") if value]
            progress["powerSavingThemes"] = {"owned": themes, "selected": login2["currThemeID"]}
        if "userTeamBattleArenaInfo" in login:
            arena = login["userTeamBattleArenaInfo"]
            progress["teamBattleArena"] = {
                "teams": lineup_values(arena.get("deckInfo", []), "heroList"),
                "presets": lineup_values(arena.get("teamBuffPreset", []), "presetNo"),
            }
            if "hiddenDeckIdx" in arena:
                progress["teamBattleArena"]["hiddenTeam"] = arena["hiddenDeckIdx"]
        if sync_path is not None:
            sync = json.loads(sync_path.read_bytes())
            if sync.get("err") != 0 or not isinstance(sync.get("desc"), dict):
                raise ValueError("Expected a successful plaintext SyncData response")
            warzone = sync["desc"].get("wzInfo")
            if isinstance(warzone, dict):
                # Only persistent personal lineup and career fields are applicable
                # to the independent server. Game keys and season counters expire.
                fields = ("defaultDeck", "teamBuffPreset", "tTrophy", "twCount", "tlCount",
                          "bwsCount", "bbScore", "bLeague", "bTime", "prevRank", "prevScore", "prevLeague")
                progress["wzInfo"] = {key: warzone[key] for key in fields if key in warzone}
            if collection_path is not None and "ctInfo" in sync["desc"]:
                progress["eventTokenArchive"] = archive_tokens(sync["desc"]["ctInfo"], collection_path, source_version)
    result = {
        "id": ("post-tutorial-12.2.0-reference-v2" if source_version == "12.2.0"
               else f"post-tutorial-{source_version}-guest-v1"),
        "sourceClientVersion": source_version,
        "targetClientVersion": "12.4.1",
        "sourceSha256": hashlib.sha256(source_bytes).hexdigest(),
        "verification": ("legacy-evidence; 12.4.1 client verification pending"
                         if source_version == "12.2.0" else
                         "E16: captured Login/Login2 from the user-selected E15 guest; local template client acceptance pending"),
        "balances": [{"resource": name, "amount": login["ugi"][name]} for name in resources],
        "characters": characters,
        "items": items,
        "progress": [
            {"name": name, "valueJson": json.dumps(value, separators=(",", ":"))}
            for name, value in progress.items()
        ],
    }
    if allow_progressed:
        result["id"] = f"imported-{source_version}-account-v2"
        result["verification"] = "Captured personal gameplay state for independent local import"
    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def lineup_values(rows: list, key: str) -> list:
    ordered = sorted(rows, key=lambda row: row["deckNo"])
    if [row["deckNo"] for row in ordered] != list(range(1, len(ordered) + 1)):
        raise ValueError("Captured Team Battle Arena lineup has missing or duplicate deck numbers")
    return [row[key] for row in ordered]


def archive_tokens(rows: list, path: Path, source_version: str) -> dict:
    definitions = json.loads(gzip.decompress(path.read_bytes()))
    if definitions["sourceVersion"] != source_version:
        raise ValueError("Captured archive tokens require a catalog from the same version")
    tokens = {(row["groupId"], row["collectionId"]): row["itemId"]
              for row in definitions["tokens"] if row["countryType"] == 0}
    groups = {group for group, _ in tokens}
    obtained, claimed = set(), set()
    for row in rows:
        group = row["ctGId"]
        if group not in groups:
            raise ValueError("Captured archive token group is absent from the target catalog")
        obtained.update(tokens[group, ident] for ident in row["ctIds"])
        if row["ctRwd"] == 1:
            claimed.add(group)
    return {"obtainedItems": sorted(obtained), "claimedGroups": sorted(claimed)}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--allow-progressed", action="store_true",
                        help="Import a progressed account instead of requiring the confirmed tutorial-complete starter")
    parser.add_argument("--sync", type=Path,
                        help="Optional saved plaintext SyncData response for a progressed import")
    parser.add_argument("--collection-content", type=Path,
                        help="Target stage collection content for mapping captured archive token IDs")
    arguments = parser.parse_args()
    if arguments.sync is not None and not arguments.allow_progressed:
        parser.error("--sync requires --allow-progressed")
    if arguments.collection_content is not None and arguments.sync is None:
        parser.error("--collection-content requires --sync")
    extract(arguments.source, arguments.output, arguments.allow_progressed, arguments.sync, arguments.collection_content)
