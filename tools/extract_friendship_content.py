"""Export the local friend UI settings from the matching text bundle."""

import argparse
import hashlib
import json
from pathlib import Path

from extract_sword_content import read_tables


def export(bundle: Path, destination: Path, version: str) -> None:
    config = read_tables(bundle, {"GAME_CONFIG"})["GAME_CONFIG"]
    limit = config["FRIEND_RECOMMAND_LIST_MAX"]
    if type(limit) is not int or limit <= 0:
        raise ValueError("Invalid friend recommendation list size")
    destination.write_text(json.dumps({
        "sourceVersion": version,
        "bundleSha256": hashlib.sha256(bundle.read_bytes()).hexdigest(),
        "recommendationLimit": limit,
    }, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundle", type=Path)
    parser.add_argument("destination", type=Path)
    parser.add_argument("--client", required=True)
    args = parser.parse_args()
    export(args.bundle, args.destination, args.client)
