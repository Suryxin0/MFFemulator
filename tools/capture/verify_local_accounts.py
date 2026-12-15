"""Verify imported A/B gameplay through encrypted HTTP using captured snapshots."""

import argparse
import http.cookiejar
import json
from pathlib import Path
import re
import sys
import urllib.parse
import urllib.request
import uuid

from Crypto.Cipher import AES
from Crypto.Util.Padding import pad
from decode_mff_protocol import BOOT_KEY, decode_response

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from tools.compare_starter import from_login


def verify(url: str, sources: list[Path], ids: list[int]) -> dict:
    client = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
    sessions = []
    checked = []

    def select(account_id):
        with client.open(url + "/") as response:
            html = response.read().decode()
        token = re.search(r'name="__RequestVerificationToken"[^>]*value="([^"]+)"', html).group(1)
        data = urllib.parse.urlencode({"accountId": account_id, "__RequestVerificationToken": token}).encode()
        with client.open(url + "/?handler=Select", data) as response:
            assert response.status == 200

    def open_session(account_id):
        with client.open(url + "/NM/PreLogin", b"") as response:
            decoded = decode_response(response.read(), [])
        desc = json.loads(decoded["plaintext"])["desc"]
        assert desc["uID"] == account_id
        return {"token": desc["sessID"][:-8], "key": (desc["sessID"][-8:] + desc["cID"][-8:]).encode()}

    def request(operation, session):
        key = session["key"]
        body = AES.new(key, AES.MODE_CBC, iv=key).encrypt(pad((operation + "?").encode(), 16))
        header = b"\xff" + len(body).to_bytes(3, "big") + b"\x00" + session["token"].encode()
        wire = AES.new(BOOT_KEY, AES.MODE_CBC, iv=BOOT_KEY).encrypt(pad(header, 16)) + body
        boundary = "mff-" + uuid.uuid4().hex
        multipart = (f'--{boundary}\r\nContent-Disposition: form-data; name="bin"\r\n'
                     'Content-Type: application/octet-stream\r\n\r\n').encode() + wire + f'\r\n--{boundary}--\r\n'.encode()
        req = urllib.request.Request(url + "/NM/FF", multipart,
                                     {"Content-Type": f"multipart/form-data; boundary={boundary}"})
        with client.open(req) as response:
            decoded = decode_response(response.read(), [key])
        payload = json.loads(decoded["plaintext"])
        assert payload["err"] == 0
        return payload["desc"]

    for source, account_id in zip(sources, ids, strict=True):
        expected = json.loads(source.read_bytes())["operations"]
        select(account_id)
        session = open_session(account_id)
        sessions.append((session, expected))
        actual = request("Login", session)
        actual_fields = from_login(actual)
        expected_fields = from_login(expected["Login"]["response"]["desc"])
        differences = [field for field in expected_fields if expected_fields[field] != actual_fields.get(field)]
        if differences:
            raise AssertionError("Gameplay fields differ: " + ", ".join(differences))
        actual2 = request("Login2", session)
        assert actual2["cardContents"] == expected["Login2"]["response"]["desc"]["cardContents"]
        for operation in ("SyncData", "RenewData"):
            assert request(operation, session)["inventory"] == actual["inventory"]
        checked.append({"accountId": account_id, "heroes": len(actual["heroList"]),
                        "inventoryRecords": len(actual["inventory"]), "matchedFields": len(expected_fields)})

    # Selection changes must not rebind older sessions to the newly selected B.
    for session, expected in sessions:
        assert from_login(request("Login", session)) == from_login(expected["Login"]["response"]["desc"])
    select(ids[0])
    session = open_session(ids[0])
    assert from_login(request("Login", session)) == from_login(sessions[0][1]["Login"]["response"]["desc"])
    return {"accounts": checked, "selectionSequence": [*ids, ids[0]],
            "oldSessionIsolation": "passed", "finalSelectedAccount": ids[0]}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--url", default="http://127.0.0.1:5080")
    parser.add_argument("--source-a", required=True, type=Path)
    parser.add_argument("--source-b", required=True, type=Path)
    parser.add_argument("--account-a", type=int, default=1)
    parser.add_argument("--account-b", type=int, default=2)
    args = parser.parse_args()
    print(json.dumps(verify(args.url.rstrip("/"), [args.source_a, args.source_b], [args.account_a, args.account_b])))
