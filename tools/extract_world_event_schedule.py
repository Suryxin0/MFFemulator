"""Export the target client's recurring World Event windows."""
import argparse
import hashlib
import json
from pathlib import Path

from extract_sword_content import read_tables


def extract(bundle, output, client):
    table = read_tables(bundle, {"WORLD_EVENT"})["WORLD_EVENT"]
    fields = ("id", "day", "startHour", "endHour", "stageId", "rewardGroup")
    windows = [{field: row[field] for field in fields}
               for row in table.get("values", table.get("list"))]
    windows.sort(key=lambda row: (row["day"], row["startHour"]))
    content = dict(schemaVersion=1, sourceVersion=client,
                   bundleSha256=hashlib.sha256(bundle.read_bytes()).hexdigest(),
                   windows=windows)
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
