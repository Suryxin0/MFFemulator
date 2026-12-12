"""Extract domain-oriented starter state from the existing local guest evidence."""

import argparse
import copy
import hashlib
import json
from pathlib import Path


def extract(source_path: Path, output_path: Path) -> None:
    source_bytes = source_path.read_bytes()
    source = json.loads(source_bytes)
    if source.get("profile", {}).get("tutorial_completed") is not True:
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
    for captured in login["inventory"]:
        details = dict(captured)
        instance_id = details.pop("isn")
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
    for field in ["guID", "earningBuddyPoint", "friendshipPoint", "deleteBuddyCount", "gSTime"]:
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
    result = {
        "id": "post-tutorial-12.2.0-reference-v2",
        "sourceClientVersion": "12.2.0",
        "targetClientVersion": "12.4.1",
        "sourceSha256": hashlib.sha256(source_bytes).hexdigest(),
        "verification": "legacy-evidence; 12.4.1 client verification pending",
        "balances": [{"resource": name, "amount": login["ugi"][name]} for name in resources],
        "characters": characters,
        "items": items,
        "progress": [
            {"name": name, "valueJson": json.dumps(value, separators=(",", ":"))}
            for name, value in progress.items()
        ],
    }
    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    arguments = parser.parse_args()
    extract(arguments.source, arguments.output)
