"""Extract verified timed activity instances and their target task definitions."""

import argparse
import hashlib
import json
from pathlib import Path

from extract_sword_content import read_tables


def main(bundle, login, output, client):
    tables = read_tables(bundle, {"ACHIEVEMENTS", "EVENT_DICE", "EVENT_ACHIEVEMENT"})
    login_reply = json.loads(json.loads(login.read_text(encoding="utf-8-sig"))["response"]["plaintext"])
    schedule = {row["eventNo"]: row for row in login_reply["desc"]["events"]}
    dice = {row["EventGroupId"]: row for row in tables["EVENT_DICE"]["values"]}
    raids = {row["achieveGroupId"] for row in tables["EVENT_ACHIEVEMENT"]["values"]}
    instances = []
    for event_id, kind, category in [(9644, 21, 200), (9652, 60, 1310), (9663, 59, 1307)]:
        wire = schedule[event_id]
        start, end = wire["sTime"], wire["eTime"]
        if wire["eventType"] != kind or start > login_reply["now"] or end < start:
            raise ValueError(f"Login does not verify the event window {event_id}")
        if kind == 59:
            client_group = json.loads(wire["extVal"])["eventGroupID"]
            task_group = dice[client_group]["AchieveGroupId"]
        else:
            client_group = task_group = wire["eventValue"]
            if kind == 60 and task_group not in raids:
                raise ValueError(f"Missing target raid task group {task_group}")
        rows = [
            dict(id=row["id"], activity=row["acheieveType"], value1=row["value1"], value2=row["value2"],
                 goal=row["complete"], prerequisite=row["requestId"],
                 daily=(kind == 59 and row["acheieveType"] != 31 or
                        kind == 21 and row["acheieveType"] in (46, 268)),
                 rewards=[dict(type=p["Type"], value=p["value"], quantity=p["qty"]) for p in row["rewards"]])
            for row in tables["ACHIEVEMENTS"]["values"]
            if row["apply"] and (row["categoryId"], row["groupId"]) == (category, task_group)
        ]
        if not rows:
            raise ValueError(f"Missing tasks for event {event_id}")
        if kind == 21:
            token = json.loads(wire["extVal"])["tokenValue"]
            if any(p["type"] != 100 or p["value"] != token for row in rows for p in row["rewards"]):
                raise ValueError(f"Event {event_id} task rewards do not match its exchange token")
        fields = ("title", "msg", "stage", "extVal", "eventValue", "ewd", "dsh", "dsm", "deh", "dem")
        instances.append(dict(id=event_id, kind=kind, start=start, end=end, clientGroup=client_group,
                              taskGroup=task_group, listing={key: wire[key] for key in fields},
                              tasks=sorted(rows, key=lambda row: row["id"])))
    output.write_text(json.dumps(dict(schemaVersion=1, sourceVersion=client,
                                     bundleSha256=hashlib.sha256(bundle.read_bytes()).hexdigest(),
                                     instances=instances), indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--login", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--client", required=True)
    args = parser.parse_args()
    main(args.bundle, args.login, args.output, args.client)
