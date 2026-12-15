"""mitmproxy addon that stores one official PreLogin key in a private session.

The addon intentionally emits only readiness metadata.  Full PreLogin plaintext
and the derived packet key never leave MFF_CAPTURE_PRIVATE_DIR.
"""

from __future__ import annotations

import json
import os
import sys
from pathlib import Path


PRIVATE_DIR = Path(os.environ["MFF_CAPTURE_PRIVATE_DIR"]).resolve()
TOOL_ROOT = Path(os.environ["MFF_CAPTURE_TOOL_ROOT"]).resolve()
PRIVATE_DIR.mkdir(parents=True, exist_ok=True)
sys.path.insert(0, str(TOOL_ROOT))

from decode_mff_protocol import BOOT_KEY, decrypt_cbc  # noqa: E402
import snappy  # type: ignore  # noqa: E402


def _write_json(name: str, value: object) -> None:
    target = PRIVATE_DIR / name
    staged = target.with_suffix(target.suffix + ".tmp")
    staged.write_text(
        json.dumps(value, ensure_ascii=False, separators=(",", ":")),
        encoding="utf-8",
    )
    staged.replace(target)


def response(flow) -> None:
    if (
        flow.request.pretty_host.lower() != "gs-mherosgb-game.netmarble.com"
        or flow.request.path.split("?", 1)[0] != "/NM/PreLogin"
        or flow.response is None
    ):
        return
    status: dict[str, object] = {
        "http_status": flow.response.status_code,
        "key_ready": False,
    }
    try:
        plain = decrypt_cbc(bytes(flow.response.content), BOOT_KEY)
        try:
            document = json.loads(plain.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError):
            document = json.loads(snappy.decompress(plain).decode("utf-8"))
        desc = document.get("desc", {})
        session_id = desc.get("sessID") if isinstance(desc, dict) else None
        client_id = desc.get("cID") if isinstance(desc, dict) else None
        if (
            document.get("err") != 0
            or not isinstance(session_id, str)
            or len(session_id) < 8
            or not isinstance(client_id, str)
            or len(client_id) < 8
        ):
            raise ValueError("PreLogin did not return valid session fields")
        packet_key = session_id[-8:] + client_id[-8:]
        _write_json("prelogin_plain.json", document)
        _write_json("packet_key.json", {"packet_key": packet_key})
        status.update(key_ready=True, key_length=len(packet_key))
    except Exception as exc:  # keep credentials out of diagnostics
        status["error_type"] = type(exc).__name__
    _write_json("bootstrap_status.json", status)
