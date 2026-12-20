"""Export permanent S.H.I.E.L.D. Archive data from the target client."""

import argparse
import gzip
import hashlib
import json
from pathlib import Path


TABLES = {"COLLECTION", "COLLECTION_STAGE", "COLLECTION_EVENT", "COLLECTION_REWARD", "COLLECTION_CONVERT",
          "COLLECTION_TOKEN", "COLLECTION_TOKEN_REWARD", "STAGE", "STRING"}
# Phase39's approved local drop rule applies to these stage types.
LOCAL_DROP_STAGE_TYPES = {19, 23, 24, 25, 26, 33, 35, 36, 61}
# Current successful sweep samples and the confirmed local per-clear policy.
LOCAL_DROP_STAGES = {340401, 450115}
PERMANENT = ("2001/01/01 00:00", "2100/01/01 00:00")


def export(bundle: Path, output: Path) -> None:
    import UnityPy

    tables = {}
    for asset in UnityPy.load(str(bundle)).objects:
        if asset.type.name != "MonoBehaviour" or (name := asset.peek_name()) not in TABLES:
            continue
        if name in tables:
            raise ValueError(f"Duplicate {name}")
        tree = asset.read_typetree()
        tables[name] = tree["table"] if name == "STRING" else tree.get("values", tree.get("list"))
    if missing := TABLES - tables.keys():
        raise ValueError(f"Missing tables: {sorted(missing)}")

    strings = dict(zip(tables["STRING"]["keys"], tables["STRING"]["values"], strict=True))
    stage_types = {row["stageId"]: row["stageType"] for row in tables["STAGE"]}
    events = {row["collectionGroupId"] for row in tables["COLLECTION_EVENT"]}
    permanent = {row["collectionId"]: row for row in tables["COLLECTION"] if row["collectionGroupId"] not in events and
                 tuple(strings[row[f"obtain{side}TimeGLKey"]] for side in ("Start", "End")) == PERMANENT}

    def source_type(row: dict) -> int:
        if row["obtainType"] == 1:
            return stage_types.get(row["obtainValue"], 0)
        return row["obtainValue"] if row["obtainType"] == 2 else 0

    links = []
    for row in tables["COLLECTION_STAGE"]:
        if row["collectionId"] not in permanent:
            continue
        stage_type = source_type(row)
        if stage_type <= 0:
            raise ValueError(f"Unresolved permanent Archive source: {row}")
        links.append(dict(row, stageType=stage_type))
    links.sort(key=lambda row: (row["collectionId"], row["obtainType"], row["obtainValue"], row["obtain"], row["prob"]))
    groups = {row["collectionGroupId"] for row in permanent.values()}
    pieces = sorted(permanent.values(), key=lambda row: row["collectionId"])
    piece_ids = {row["collectionId"] for row in pieces}
    rewards = sorted((row for row in tables["COLLECTION_REWARD"] if row["collectionGroupId"] in groups),
                     key=lambda row: row["rewardId"])
    recipes = sorted((row for row in tables["COLLECTION_CONVERT"] if row["collectionId"] in piece_ids),
                     key=lambda row: (row["collectionId"], row["materialGroup"], row["material"]))
    tokens = sorted(tables["COLLECTION_TOKEN"], key=lambda row: (row["groupId"], row["collectionId"]))
    token_rewards = sorted(tables["COLLECTION_TOKEN_REWARD"], key=lambda row: row["groupId"])
    with bundle.open("rb") as stream:
        fingerprint = hashlib.file_digest(stream, "sha256").hexdigest()
    if LOCAL_DROP_STAGES - {row["obtainValue"] for row in links if row["obtainType"] == 1}:
        raise ValueError("A confirmed Archive source is missing from the target stage table")
    document = {"schemaVersion": 3, "sourceVersion": "12.4.1", "sourceBuild": 280093, "bundleSha256": fingerprint,
                "pieces": pieces, "links": links, "rewards": rewards, "recipes": recipes,
                "localDropStageTypes": sorted(LOCAL_DROP_STAGE_TYPES), "localDropStages": sorted(LOCAL_DROP_STAGES),
                "tokens": tokens, "tokenRewards": token_rewards}
    encoded = (json.dumps(document, ensure_ascii=False, sort_keys=True, separators=(",", ":")) + "\n").encode("utf-8")
    output.write_bytes(gzip.compress(encoded, mtime=0))
    print(f"{len(groups)} permanent groups, {len(pieces)} pieces, {len(links)} sources, {len(rewards)} rewards, {len(recipes)} recipes")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    export(args.bundle, args.output)
