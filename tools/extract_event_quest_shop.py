"""Match event quest token prices and listing windows against the target shop snapshot."""
import argparse
import gzip
import hashlib
import json
from pathlib import Path


def extract(shop, login, output):
    raw = login.read_bytes()
    capture = json.loads(raw.decode("utf-8-sig"))
    if capture["request"]["plaintext"].split("?", 1)[0] != "Login":
        raise ValueError("the supplied sample is not a Login response")
    response = json.loads(capture["response"]["plaintext"])
    desc = response["desc"]
    if isinstance(desc, str):
        desc = json.loads(desc)
    with gzip.open(shop, "rt", encoding="utf-8") as stream:
        catalog = json.load(stream)

    offers = catalog["goods"].values()
    groups = []
    for event in desc["events"]:
        if event["eventType"] != 21:
            continue
        token = json.loads(event["extVal"])["tokenValue"]
        matches = [row for row in offers if row["cate"] == 12 and row["pT"] == 100 and
                   row["pID"] == token and row["st"] == event["sTime"] and row["et"] > event["eTime"]]
        if matches:
            groups.append(dict(event=event["eventNo"], token=token, starts=event["sTime"],
                               goods=sorted(row["id"] for row in matches)))
    if not groups:
        raise ValueError("no event quest shop listings matched the target snapshot")
    result = dict(schemaVersion=1, sourceVersion=catalog["sourceVersion"], clientBuild=catalog["clientBuild"],
                  sourceShopVersion=catalog["sourceShopVersion"], sourceSha256=catalog["sourceSha256"],
                  bundleSha256=catalog["bundleSha256"], loginSha256=hashlib.sha256(raw).hexdigest(),
                  groups=sorted(groups, key=lambda row: row["event"]))
    output.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8", newline="\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--shop", type=Path, required=True)
    parser.add_argument("--login", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    extract(args.shop, args.login, args.output)


if __name__ == "__main__":
    main()
