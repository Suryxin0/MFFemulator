"""Extract domain-oriented starter state from the existing local guest evidence."""

import argparse
import copy
import hashlib
import json
from pathlib import Path


def extract(source_path: Path, output_path: Path, allow_progressed: bool = False) -> None:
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
        result["id"] = f"imported-{source_version}-account-v1"
        result["verification"] = "Captured account gameplay state for local import; identity/social links cleared; full module import pending"
    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--allow-progressed", action="store_true",
                        help="Import a progressed account instead of requiring the confirmed tutorial-complete starter")
    arguments = parser.parse_args()
    extract(arguments.source, arguments.output, arguments.allow_progressed)
