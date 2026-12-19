"""Export the tutorial IDs and branches used by the target client."""

import argparse
import hashlib
import json
from pathlib import Path

from extract_artifact_content import unique
from extract_sword_content import read_tables


def export(bundle: Path, output: Path) -> None:
    tables = read_tables(bundle, {"TUTORIAL"})
    rows = unique(tables["TUTORIAL"]["list"], lambda row: row["id"], "tutorial")
    if not rows or any(key <= 0 or row["branch"] < 0 for key, row in rows.items()):
        raise ValueError("Invalid tutorial ID or branch")
    data = {
        "sourceVersion": "12.4.1",
        "bundleSha256": hashlib.sha256(bundle.read_bytes()).hexdigest(),
        "tutorials": {key: row["branch"] for key, row in sorted(rows.items())},
    }
    output.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")
    print(f"{len(rows)} tutorial definitions")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    export(args.bundle, args.output)
