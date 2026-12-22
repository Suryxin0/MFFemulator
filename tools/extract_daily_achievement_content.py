"""Export target client daily achievement definitions and the observed starter roster."""

import argparse
import hashlib
import json
from pathlib import Path


# The directly observed five-slot 12.4.1 starter roster. These are static
# mission IDs only. No account progress or reward status comes from the capture.
STARTER_TASKS = (1011080, 1011090, 1011050, 1011070, 1011060)


def extract(bundle, output, client):
    import UnityPy

    achievements, = (obj.read_typetree() for obj in UnityPy.load(str(bundle)).objects
                     if obj.type.name == "MonoBehaviour" and obj.peek_name() == "ACHIEVEMENTS")
    rows = []
    for row in achievements["values"]:
        if row["categoryId"] != 1 or not row["apply"]:
            continue
        rewards = row["rewards"]
        if not any(reward["Type"] == 999 for reward in rewards) and row["acheieveType"] != 20:
            continue
        rows.append({"id": row["id"], "group": row["groupId"], "activity": row["acheieveType"],
                     "goal": row["complete"], "value1": row["value1"], "value2": row["value2"],
                     "passPoints": row["passPoint"],
                     "rewards": [{"type": reward["Type"], "value": reward["value"], "quantity": reward["qty"]}
                                 for reward in rewards]})
    if not set(STARTER_TASKS) <= {row["id"] for row in rows if row["group"] == 1001}:
        raise ValueError("The observed starter roster is absent from the target daily definitions")
    data = {"schemaVersion": 1, "sourceVersion": client, "bundleSha256": hashlib.sha256(bundle.read_bytes()).hexdigest(),
            "starterTasks": STARTER_TASKS, "definitions": sorted(rows, key=lambda row: row["id"])}
    output.write_bytes((json.dumps(data, indent=2) + "\n").encode("utf-8"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--client", required=True)
    args = parser.parse_args()
    extract(args.bundle, args.output, args.client)
