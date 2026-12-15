"""Compare an offline Login export or partial UI observations with the starter template."""

import argparse
import hashlib
import json
from pathlib import Path


TEMPLATE = Path(__file__).resolve().parents[1] / "content/12.4.1/starter-template.json"
RESOURCES = ("ge", "gmaxE", "gcoin", "gcashFree", "gcashPay", "gbp")
FLAGS = ("introTutorialSkip", "afterTutorialBranch")
SCALARS = RESOURCES + FLAGS + (
    "cash", "sLv", "heroCount", "itemCount", "stageClearCount", "maxis",
    "clearTickets", "occupiedSlots",
)
ROWS = {"heroes": ("id", "lv", "exp"), "items": ("id", "type", "qty")}


def select(observation):
    """Only typed, recognized gameplay values may appear in a report."""
    result = {}
    for key in SCALARS:
        if key in observation:
            if type(observation[key]) is not int:
                raise ValueError(f"Expected an integer for {key}")
            result[key] = observation[key]
    for key in ("tutorials", "heroLevels"):
        if key in observation:
            values = observation[key]
            if not isinstance(values, list) or any(type(i) is not int for i in values):
                raise ValueError(f"Expected numbers for {key}")
            result[key] = sorted(values) if key == "heroLevels" else values
    if "nameChangeTicketPresent" in observation:
        present = observation["nameChangeTicketPresent"]
        if type(present) is not bool:
            raise ValueError("Expected a boolean for ticket presence")
        result["nameChangeTicketPresent"] = present
    for key, fields in ROWS.items():
        if key not in observation:
            continue
        rows = observation[key]
        if not isinstance(rows, list) or any(
            not isinstance(row, dict) or any(type(row.get(k)) is not int for k in fields)
            for row in rows
        ):
            raise ValueError(f"Incomplete or non-numeric {key}")
        result[key] = sorted([[row[k] for k in fields] for row in rows])
        count_key = "heroCount" if key == "heroes" else "itemCount"
        if result.get(count_key, len(rows)) != len(rows):
            raise ValueError(f"Conflicting {count_key}")
        result[count_key] = len(rows)
    derived = {}
    if "heroes" in result:
        derived["heroLevels"] = sorted(row[1] for row in result["heroes"])
    if "items" in result:
        # E03 catalog. Inventory records and the UI's occupied slots are distinct.
        derived["clearTickets"] = sum(q for i, t, q in result["items"] if (i, t) == (2001, 301))
        derived["nameChangeTicketPresent"] = any(
            (i, t) == (8002, 306) and q > 0 for i, t, q in result["items"]
        )
    for key, value in derived.items():
        if result.get(key, value) != value:
            raise ValueError(f"Conflicting {key}")
        result[key] = value
    if "heroLevels" in result and "heroCount" in result and len(result["heroLevels"]) != result["heroCount"]:
        raise ValueError("Conflicting hero levels and count")
    if not result:
        raise ValueError("No supported gameplay observations")
    return result


def from_login(desc):
    values = {key: desc[key] for key in (*FLAGS, "tutorials", "maxis") if key in desc}
    balances = desc.get("ugi", {})
    values.update({key: balances[key] for key in RESOURCES if key in balances})
    profile = desc.get("accountInfo", {})
    for key in ("sLv", "cash"):
        if key in profile:
            values[key] = profile[key]
    for source, field in (("heroList", "heroes"), ("inventory", "items")):
        if source in desc:
            values[field] = desc[source]
    stage = desc.get("stagePlayInfo", {})
    if isinstance(stage.get("stageClearInfo"), list):
        values["stageClearCount"] = len(stage["stageClearInfo"])
    return select(values)


def from_template(template):
    balances = {row["resource"]: row["amount"] for row in template["balances"]}
    progress = {row["name"]: json.loads(row["valueJson"]) for row in template["progress"]}
    progress["accountInfo"]["cash"] = balances["gcashFree"] + balances["gcashPay"]
    return from_login({
        **progress,
        "ugi": balances,
        "heroList": [{"id": c["characterId"], "lv": c["level"], "exp": c["experience"]}
                     for c in template["characters"]],
        "inventory": [{"id": i["itemId"], "type": i["itemType"], "qty": i["quantity"]}
                      for i in template["items"]],
    })


def compare(source, template, version):
    document = json.loads(source)
    if document.get("clientVersion", version) != version:
        raise ValueError("Sample version does not match the requested version")
    if "observed" in document:
        kind = "partial_observation"
        observed = select(document["observed"])
    else:
        if "operations" in document:
            kind = "offline_state"
            response = document["operations"]["Login"]["response"]
        else:
            kind = "login_export"
            response = document
        if response.get("err", 0) != 0 or not isinstance(response.get("desc"), dict):
            raise ValueError("Expected a successful Login export")
        if not {"heroList", "accountInfo", "tutorials"}.intersection(response["desc"]):
            raise ValueError("Missing Login fields, refresh data cannot replace Login")
        observed = from_login(response["desc"])
    reference = from_template(template)
    return {
        "sampleVersion": version,
        "sourceKind": kind,
        "sourceSha256": hashlib.sha256(source).hexdigest(),
        "reference": template["id"],
        "observed": observed,
        "matched": sorted(k for k, v in observed.items() if k in reference and reference[k] == v),
        "different": {k: {"baseline": reference[k], "sample": v}
                      for k, v in observed.items() if k in reference and reference[k] != v},
        "unobserved": sorted(reference.keys() - observed.keys()),
        "withoutBaseline": sorted(observed.keys() - reference.keys()),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", required=True, type=Path)
    parser.add_argument("--version", required=True, choices=("12.2.0", "12.4.1"))
    args = parser.parse_args()
    try:
        result = compare(args.source.read_bytes(), json.loads(TEMPLATE.read_bytes()), args.version)
    except (ValueError, KeyError, TypeError, AttributeError) as exc:
        parser.error(f"Invalid sample or template ({type(exc).__name__})")
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()
