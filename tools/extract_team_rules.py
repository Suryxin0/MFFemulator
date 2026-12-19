"""Export roster unlock prices from the matching client text bundle."""

import argparse
import hashlib
import json
from pathlib import Path

from extract_sword_content import read_tables


def export(bundle: Path, output: Path, client: str) -> None:
    config = read_tables(bundle, {"GAME_CONFIG"})["GAME_CONFIG"]
    prices = [config["UNLOCK_TEAM_GROUP_4"], config["UNLOCK_TEAM_GROUP_5"]]
    if any(type(price) is not int or price < 0 for price in prices):
        raise ValueError("Invalid team deck price")
    output.write_text(json.dumps({
        "sourceVersion": client,
        "bundleSha256": hashlib.sha256(bundle.read_bytes()).hexdigest(),
        "deckPrices": prices,
    }, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--client", required=True)
    args = parser.parse_args()
    export(args.bundle, args.output, args.client)
