"""Export board start positions from the target client's event dice tables."""
import argparse
import hashlib
import json
from pathlib import Path

from extract_sword_content import read_tables


def extract(bundle, output, client):
    tables = read_tables(bundle, {"EVENT_DICE", "EVENT_DICE_BOARD"})

    def rows(name):
        table = tables[name]
        return table.get("values", table.get("list"))

    starts = {}
    for row in rows("EVENT_DICE_BOARD"):
        if row["BoardType"] != 1:
            continue
        board = row["BoardGroupId"]
        if board in starts:
            raise ValueError(f"duplicate start for board {board}")
        starts[board] = row["DiceBoardId"]

    groups = sorted(({
        "id": row["EventGroupId"],
        "heroStart": starts[row["BoardGroupId"]],
        "villainStart": row["VillainStartPosId"],
    } for row in rows("EVENT_DICE")), key=lambda row: row["id"])
    content = dict(schemaVersion=1, sourceVersion=client,
                   bundleSha256=hashlib.sha256(bundle.read_bytes()).hexdigest(), groups=groups)
    output.write_text(json.dumps(content, indent=2) + "\n", encoding="utf-8", newline="\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--client", required=True)
    args = parser.parse_args()
    extract(args.bundle, args.output, args.client)


if __name__ == "__main__":
    main()
