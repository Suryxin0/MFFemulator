import importlib.util
import json
from pathlib import Path
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools/capture"))
import decode_mff_protocol as decoder
from export_account_state import export
from Crypto.Cipher import AES
from Crypto.Util.Padding import pad


class CaptureTests(unittest.TestCase):
    def test_independent_vectors_and_long_session_header(self):
        fixture = json.loads((ROOT / "tests/MFFemulator.Tests/Fixtures/codec-vectors.json").read_bytes())
        key = fixture["packetKey"].encode()
        decoded = decoder.decode_request_bin(bytes.fromhex(fixture["requestHex"]), [key])
        self.assertEqual(fixture["requestPlaintext"], decoded["plaintext"])
        for name in ("plainResponseHex", "compressedResponseHex"):
            self.assertEqual(fixture["responseJson"],
                             decoder.decode_response(bytes.fromhex(fixture[name]), [key])["plaintext"])
        body = AES.new(key, AES.MODE_CBC, iv=key).encrypt(pad(b"Login?", 16))
        session = b"a" * 128
        header = b"\xff" + len(body).to_bytes(3, "big") + b"\x00" + session
        wire = AES.new(decoder.BOOT_KEY, AES.MODE_CBC, iv=decoder.BOOT_KEY).encrypt(pad(header, 16)) + body
        decoded = decoder.decode_request_bin(wire, [key])
        self.assertEqual("Login?", decoded["plaintext"])
        self.assertEqual(session.decode(), decoded["_header_session"])

    def test_tcp_overlap_reorder_and_missing_bytes(self):
        self.assertEqual(b"abcdefgh", decoder.reassemble_segments({103: b"defgh", 100: b"abcde"}))
        self.assertEqual(b"abcdefgh", decoder.reassemble_segments({100: b"abcdefgh", 102: b"cde"}))
        with self.assertRaises(ValueError):
            decoder.reassemble_segments({100: b"abc", 105: b"fgh"})
        with self.assertRaises(ValueError):
            decoder.reassemble_segments({100: b"abcd", 102: b"XX"})

    def test_chunked_and_truncated_http_do_not_create_false_complete_response(self):
        prefix = b"HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n"
        self.assertEqual(b"abcde", decoder.parse_http_stream(prefix + b"3\r\nabc\r\n2\r\nde\r\n0\r\n\r\n")[0]["body"])
        for body in (b"3\r\nab", b"3\r\nabc\r\n", b"3\r\nabc\r\n0\r\n"):
            self.assertEqual([], decoder.parse_http_stream(prefix + body))
        self.assertEqual([], decoder.parse_http_stream(b"HTTP/1.1 200 OK\r\nContent-Length: 5\r\n\r\nabc"))

    def test_export_requires_both_login_operations_from_one_session(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            login = {"accountInfo": {}, "ugi": {}, "heroList": [{"id": 1}],
                     "inventory": [], "tutorials": [], "stagePlayInfo": {}}
            def write(name, operation, session, desc):
                (root / name).write_text(json.dumps({
                    "request": {"decoded": True, "plaintext": operation + "?", "_header_session": session},
                    "response": {"decoded": True, "plaintext": json.dumps({"err": 0, "desc": desc})},
                }), encoding="utf-8")
            write("001.json", "Login", "a", login)
            with self.assertRaises(ValueError):
                export(root, root / "state.json", "12.4.1", True)
            write("002.json", "Login2", "b", {"cardContents": {}})
            with self.assertRaises(ValueError):
                export(root, root / "state.json", "12.4.1", True)
            write("002.json", "Login2", "a", {"cardContents": {}})
            report = export(root, root / "state.json", "12.4.1", True)
            self.assertEqual(["Login", "Login2"], report["operations"])
            self.assertEqual(1, report["heroes"])

    def test_prelogin_observer_derives_packet_key_from_independent_session_halves(self):
        from types import SimpleNamespace
        from unittest.mock import patch
        with tempfile.TemporaryDirectory() as directory:
            with patch.dict("os.environ", {"MFF_CAPTURE_PRIVATE_DIR": directory,
                                          "MFF_CAPTURE_TOOL_ROOT": str(ROOT / "tools/capture")}):
                spec = importlib.util.spec_from_file_location("capture_observer_test", ROOT / "tools/capture/official_capture_bootstrap_observer.py")
                observer = importlib.util.module_from_spec(spec)
                spec.loader.exec_module(observer)
            document = {"err": 0, "desc": {"sessID": "s" * 22 + "01234567", "cID": "c" * 32 + "89abcdef"}}
            wire = AES.new(decoder.BOOT_KEY, AES.MODE_CBC, iv=decoder.BOOT_KEY).encrypt(pad(json.dumps(document).encode(), 16))
            flow = SimpleNamespace(request=SimpleNamespace(pretty_host="gs-mherosgb-game.netmarble.com", path="/NM/PreLogin"),
                                   response=SimpleNamespace(status_code=200, content=wire))
            observer.response(flow)
            path = Path(directory)
            self.assertEqual("0123456789abcdef", json.loads((path / "packet_key.json").read_bytes())["packet_key"])
            status = json.loads((path / "bootstrap_status.json").read_bytes())
            self.assertTrue(status["key_ready"])
            self.assertNotIn("01234567", json.dumps(status))


if __name__ == "__main__":
    unittest.main()
