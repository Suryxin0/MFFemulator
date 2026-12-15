#!/usr/bin/env python3
"""Decode MFF's HTTP game packets from local PCAP captures.

Full plaintext is written to a private analysis directory. Console output and the
summary intentionally omit account identifiers, tokens, and field values.
"""

from __future__ import annotations

import argparse
import hashlib
import ipaddress
import json
import re
import sys
import urllib.parse
from pathlib import Path

ROOT = Path(__file__).resolve().parent
PRIVATE_ROOT = ROOT.parents[1] / "research/private/capture"

import dpkt  # type: ignore
import snappy  # type: ignore
from Crypto.Cipher import AES  # type: ignore
from Crypto.Util.Padding import unpad  # type: ignore


BOOT_HALF = b"!YJKLNGD"
BOOT_KEY = BOOT_HALF * 2


def decode_l2(buf: bytes, datalink: int):
    if datalink == dpkt.pcap.DLT_EN10MB:
        return dpkt.ethernet.Ethernet(buf).data
    if datalink == dpkt.pcap.DLT_LINUX_SLL:
        return dpkt.sll.SLL(buf).data
    if datalink == 276:
        return dpkt.sll2.SLL2(buf).data
    return None


def address(raw: bytes) -> str:
    return str(ipaddress.ip_address(raw))


def decrypt_cbc(data: bytes, key: bytes) -> bytes:
    if not data or len(data) % AES.block_size:
        raise ValueError("ciphertext length is not block aligned")
    material = key[:16].ljust(16, b"\0")
    return unpad(AES.new(material, AES.MODE_CBC, iv=material).decrypt(data), AES.block_size)


def parse_http_stream(stream: bytes) -> list[dict]:
    messages: list[dict] = []
    pattern = re.compile(br"(?:GET|POST|PUT|DELETE|HEAD) [^\r\n]+ HTTP/1\.[01]\r\n|HTTP/1\.[01] [0-9]{3} [^\r\n]*\r\n", re.I)
    pos = 0
    while True:
        match = pattern.search(stream, pos)
        if not match:
            break
        end_header = stream.find(b"\r\n\r\n", match.start())
        if end_header < 0:
            break
        raw_header = stream[match.start():end_header].decode("latin1", "replace")
        lines = raw_header.split("\r\n")
        headers: dict[str, str] = {}
        for line in lines[1:]:
            if ":" in line:
                name, value = line.split(":", 1)
                headers[name.lower()] = value.strip()
        body_start = end_header + 4
        transfer_encoding = headers.get("transfer-encoding", "").lower()
        if "chunked" in transfer_encoding:
            body_parts: list[bytes] = []
            cursor = body_start
            body_end = body_start
            complete = False
            while cursor < len(stream):
                line_end = stream.find(b"\r\n", cursor)
                if line_end < 0:
                    break
                size_text = stream[cursor:line_end].split(b";", 1)[0].strip()
                try:
                    chunk_size = int(size_text, 16)
                except ValueError:
                    break
                cursor = line_end + 2
                if chunk_size == 0:
                    if stream[cursor:cursor + 2] == b"\r\n":
                        body_end = cursor + 2
                        complete = True
                    else:
                        trailer_end = stream.find(b"\r\n\r\n", cursor)
                        body_end = trailer_end + 4 if trailer_end >= 0 else cursor
                        complete = trailer_end >= 0
                    break
                chunk_end = cursor + chunk_size
                if chunk_end + 2 > len(stream) or stream[chunk_end:chunk_end + 2] != b"\r\n":
                    break
                body_parts.append(stream[cursor:chunk_end])
                cursor = chunk_end + 2
                body_end = cursor
            body = b"".join(body_parts)
            if not complete:
                break
        else:
            try:
                body_size = int(headers.get("content-length", "0"))
            except ValueError:
                break
            if body_size < 0 or body_start + body_size > len(stream):
                break
            body = stream[body_start:body_start + body_size]
            body_end = body_start + body_size
        first = lines[0]
        is_request = not first.upper().startswith("HTTP/")
        method = target = status = ""
        if is_request:
            method, target, _ = first.split(" ", 2)
        else:
            parts = first.split(" ", 2)
            status = parts[1] if len(parts) > 1 else ""
        messages.append({
            "offset": match.start(), "request": is_request, "method": method,
            "target": target, "status": status, "headers": headers, "body": body,
        })
        pos = max(body_end, match.end())
    return messages


def multipart_bin(body: bytes) -> bytes | None:
    match = re.search(br'name="bin"[^\r\n]*\r\n(?:[^\r\n]*\r\n)*\r\n(.*?)\r\n--', body, re.I | re.S)
    return match.group(1) if match else None


def decode_request_bin(blob: bytes, packet_keys: list[bytes]) -> dict:
    result: dict = {"wire_size": len(blob), "decoded": False}
    if len(blob) < 32 or len(blob) % AES.block_size:
        result["error"] = "invalid encrypted frame size"
        return result
    # The first CBC block carries the encrypted body length, including frames
    # with long session fields. Do not guess a limited set of header lengths.
    prefix = AES.new(BOOT_KEY, AES.MODE_CBC, iv=BOOT_KEY).decrypt(blob[:16])
    body_size = int.from_bytes(prefix[1:4], "big")
    header_size = len(blob) - body_size
    if (prefix[0] != 0xFF or body_size < 16 or body_size % 16
            or header_size < 16 or header_size % 16):
        result["error"] = "invalid encrypted frame lengths"
        return result
    for header_size in [header_size]:
        encrypted_header, encrypted_body = blob[:header_size], blob[header_size:]
        try:
            header = decrypt_cbc(encrypted_header, BOOT_KEY)
        except Exception:
            continue
        if len(header) < 5 or header[0] != 0xFF:
            continue
        declared_size = int.from_bytes(header[1:4], "big")
        if declared_size != len(encrypted_body):
            continue
        result.update({
            "header_cipher_size": header_size,
            "body_cipher_size": len(encrypted_body),
            "header_session_length": len(header) - 5,
            "header_random_byte": header[4],
            "_header_session": header[5:].decode("ascii", "replace"),
        })
        for label, key in [("bootstrap", BOOT_KEY), *[(f"packet-{i}", k) for i, k in enumerate(packet_keys)]]:
            try:
                plain = decrypt_cbc(encrypted_body, key)
                text = plain.decode("utf-8")
            except Exception:
                continue
            result.update({"decoded": True, "key_kind": label, "plaintext": text})
            break
        return result
    result["error"] = "no valid encrypted header split"
    return result


def decode_response(blob: bytes, packet_keys: list[bytes]) -> dict:
    result: dict = {"wire_size": len(blob), "decoded": False}
    candidates = [("bootstrap", BOOT_KEY), *[(f"packet-{i}", k) for i, k in enumerate(packet_keys)]]
    for label, key in candidates:
        try:
            compressed = decrypt_cbc(blob, key)
        except Exception:
            continue
        codec = "snappy"
        try:
            plain = snappy.decompress(compressed)
            text = plain.decode("utf-8")
        except Exception:
            codec = "plain"
            try:
                plain = compressed
                text = plain.decode("utf-8")
            except Exception:
                continue
        result.update({
            "decoded": True, "key_kind": label, "codec": codec, "compressed_size": len(compressed),
            "plaintext_size": len(plain), "plaintext": text,
        })
        return result
    result["error"] = "no candidate key produced UTF-8 Snappy data"
    return result


def sensitive_key_candidates(value, parent=""):
    if isinstance(value, dict):
        for key, child in value.items():
            label = str(key).lower()
            if isinstance(child, str) and "key" in label and 8 <= len(child) <= 64:
                yield parent + "/" + str(key), child
            yield from sensitive_key_candidates(child, parent + "/" + str(key))
    elif isinstance(value, list):
        for index, child in enumerate(value):
            yield from sensitive_key_candidates(child, parent + f"/{index}")


def collect_flows(path: Path) -> dict:
    segments: dict[tuple, dict[int, bytes]] = {}
    with path.open("rb") as handle:
        try:
            reader = dpkt.pcap.Reader(handle)
        except ValueError:
            handle.seek(0)
            reader = dpkt.pcapng.Reader(handle)
        link = reader.datalink()
        for _ts, frame in reader:
            try:
                packet = decode_l2(frame, link)
                if not isinstance(packet, (dpkt.ip.IP, dpkt.ip6.IP6)) or not isinstance(packet.data, dpkt.tcp.TCP):
                    continue
                tcp = packet.data
                payload = bytes(tcp.data)
                if not payload:
                    continue
                key = (address(packet.src), tcp.sport, address(packet.dst), tcp.dport)
                parts = segments.setdefault(key, {})
                previous = parts.get(tcp.seq)
                if previous is None or len(payload) > len(previous):
                    parts[tcp.seq] = payload
            except Exception:
                continue
    return {key: reassemble_segments(parts) for key, parts in segments.items()}


def reassemble_segments(parts: dict[int, bytes]) -> bytes:
    """Handle reordered and overlapping retransmissions without joining gaps."""
    stream = bytearray()
    origin = min(parts)
    for sequence, payload in sorted(parts.items()):
        offset = sequence - origin
        if offset > len(stream):
            raise ValueError("TCP capture contains a gap; preserve the PCAP and recapture")
        overlap = min(len(stream) - offset, len(payload))
        if stream[offset:offset + overlap] != payload[:overlap]:
            raise ValueError("TCP retransmission has conflicting bytes")
        stream.extend(payload[overlap:])
    return bytes(stream)


def redact_record(record: dict) -> dict:
    safe = {key: value for key, value in record.items() if key != "plaintext" and not key.startswith("_")}
    text = record.get("plaintext")
    if isinstance(text, str):
        safe["plaintext_sha256"] = hashlib.sha256(text.encode()).hexdigest()
        safe["plaintext_length"] = len(text)
        try:
            parsed = json.loads(text)
            safe["json_top_level"] = sorted(parsed.keys()) if isinstance(parsed, dict) else type(parsed).__name__
        except Exception:
            safe["form_parameter_names"] = sorted(set(re.findall(r"(?:^|&)([^=&]+)=", text)))
    return safe


def process_capture(path: Path, private_dir: Path, packet_keys: list[bytes]) -> dict:
    flows = collect_flows(path)
    flow_messages = {key: parse_http_stream(data) for key, data in flows.items()}
    transactions = []
    for key, requests in flow_messages.items():
        requests = [msg for msg in requests if msg["request"]]
        if not requests:
            continue
        reverse = (key[2], key[3], key[0], key[1])
        responses = [msg for msg in flow_messages.get(reverse, [])
                     if not msg["request"] and int(msg["status"]) >= 200]
        for index, request in enumerate(requests):
            host = request["headers"].get("host", "")
            if request["target"].split("?", 1)[0] != "/NM/FF":
                continue
            decoded_request = decode_request_bin(multipart_bin(request["body"]) or b"", packet_keys)
            response = responses[index] if index < len(responses) else None
            decoded_response = decode_response(response["body"], packet_keys) if response else {"decoded": False, "error": "missing response"}
            number = len(transactions) + 1
            private_record = {
                "capture": path.name, "number": number, "host": host,
                "request": decoded_request, "response": decoded_response,
            }
            (private_dir / f"{path.stem}_{number:03d}.json").write_text(
                json.dumps(private_record, ensure_ascii=False, indent=2), encoding="utf-8"
            )
            transactions.append({
                "number": number,
                "request": redact_record(decoded_request),
                "response": redact_record(decoded_response),
            })
    return {"capture": path.name, "transaction_count": len(transactions), "transactions": transactions}


def discover_keys(private_dir: Path) -> list[bytes]:
    found: list[bytes] = []
    halves: list[bytes] = []
    for path in private_dir.glob("*.json"):
        try:
            record = json.loads(path.read_text(encoding="utf-8"))
        except Exception:
            continue
        session = record.get("request", {}).get("_header_session")
        if isinstance(session, str) and len(session) >= 8:
            halves.append(session[-8:].encode())
        for side in ("request", "response"):
            text = record.get(side, {}).get("plaintext")
            if not isinstance(text, str):
                continue
            try:
                parsed = json.loads(text)
            except Exception:
                parsed = None
            if parsed is not None:
                values = (value for _where, value in sensitive_key_candidates(parsed))
            else:
                query = text.split("?", 1)[-1]
                values = (
                    value for name, value in urllib.parse.parse_qsl(query, keep_blank_values=True)
                    if name.lower() in {"ckey", "cid", "key", "gamekey", "packetkey"}
                )
            for value in values:
                raw = value.encode()
                if len(raw) >= 8:
                    halves.append(raw[-8:])
                variants = [raw]
                if 1 <= len(raw) < 16:
                    variants.append((raw * ((16 + len(raw) - 1) // len(raw)))[:16])
                for candidate in variants:
                    if 1 <= len(candidate) <= 64 and candidate not in found and candidate != BOOT_KEY:
                        found.append(candidate)
    halves = list(dict.fromkeys(halves))
    for left in halves:
        for right in halves:
            candidate = left + right
            if candidate not in found and candidate != BOOT_KEY:
                found.append(candidate)
    return found


def load_packet_keys(paths: list[Path]) -> list[bytes]:
    keys: list[bytes] = []
    for path in paths:
        record = json.loads(path.read_text(encoding="utf-8"))
        value = record.get("packet_key")
        if not isinstance(value, str) or not value:
            raise ValueError(f"packet_key is missing from {path}")
        raw = value.encode("utf-8")
        if raw not in keys and raw != BOOT_KEY:
            keys.append(raw)
    return keys


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("captures", type=Path, nargs="+")
    parser.add_argument("--private-dir", type=Path, default=PRIVATE_ROOT / "decoded")
    parser.add_argument("--summary", type=Path, default=PRIVATE_ROOT / "decoded_protocol_summary.json")
    parser.add_argument("--key-file", type=Path, action="append", default=[])
    args = parser.parse_args()
    args.private_dir.mkdir(parents=True, exist_ok=True)

    packet_keys = load_packet_keys(args.key_file)
    supplied_key_count = len(packet_keys)
    summaries = [process_capture(path, args.private_dir, packet_keys) for path in args.captures]
    discovered = discover_keys(args.private_dir)
    added = [key for key in discovered if key not in packet_keys]
    packet_keys.extend(added)
    if added:
        summaries = [process_capture(path, args.private_dir, packet_keys) for path in args.captures]

    report = {
        "bootstrap_key_source": "UnityPluginCommon.getAesKey repeated twice",
        "supplied_packet_key_count": supplied_key_count,
        "discovered_packet_key_count": len(added),
        "candidate_packet_key_count": len(packet_keys),
        "captures": summaries,
    }
    args.summary.parent.mkdir(parents=True, exist_ok=True)
    args.summary.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps(report, ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
