"""Summarize an offline trace or observe the project's own loopback HTTP service."""

import argparse
import hashlib
import json
import os
import shutil
import subprocess
import tempfile
from collections import Counter
from datetime import datetime, timezone
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
FIELDS = ("frame.len", "http.request", "http.response.code", "http.content_type",
          "tcp.analysis.retransmission")


def summarize(lines):
    frames = size = requests = binary = retransmissions = 0
    responses = Counter()
    for line in lines:
        length, request, status, content_type, retransmit = line.rstrip("\r\n").split("\t")
        frames += 1
        size += int(length)
        requests += bool(request)
        retransmissions += bool(retransmit)
        if status:
            responses[str(int(status))] += 1
            binary += content_type.partition(";")[0].strip().lower() == "application/octet-stream"
    return dict(frames=frames, frameBytes=size, httpRequests=requests,
                httpResponses=dict(responses), binaryResponses=binary,
                tcpRetransmissions=retransmissions)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--pcap", type=Path, help="Existing PCAP or PCAPNG file")
    source.add_argument("--local", action="store_true", help="Only localhost TCP 5080")
    parser.add_argument("--seconds", type=int, default=15)
    parser.add_argument("--tshark", default=shutil.which("tshark") or "F:/Software/Wireshark/tshark.exe")
    args = parser.parse_args()
    tmp = ROOT / ".local/tmp"
    config = ROOT / ".local/wireshark"
    for path in (tmp, config):
        path.mkdir(parents=True, exist_ok=True)
    env = dict(os.environ, TMP=str(tmp), TEMP=str(tmp), TMPDIR=str(tmp),
               WIRESHARK_CONFIG_DIR=str(config))
    command = [args.tshark, "-n"]
    report = {"startedUtc": datetime.now(timezone.utc).isoformat()}
    if args.pcap:
        with args.pcap.open("rb") as stream:
            report.update(source="offline", sha256=hashlib.file_digest(stream, "sha256").hexdigest())
        command.extend(["-r", str(args.pcap.resolve())])
    else:
        if args.seconds < 1:
            parser.error("--seconds must be positive")
        report.update(source="local-5080", seconds=args.seconds)
        command.extend(["-i", r"\Device\NPF_Loopback", "-p", "-a", f"duration:{args.seconds}",
                        "-f", "ip and src host 127.0.0.1 and dst host 127.0.0.1 and tcp port 5080",
                        "-d", "tcp.port==5080,http"])
    command.extend(["-T", "fields", "-E", "occurrence=f"])
    for field in FIELDS:
        command.extend(["-e", field])
    # Persist only aggregate counters. Never save payloads, cookies, addresses or request URIs.
    with tempfile.TemporaryDirectory(dir=tmp) as scratch:
        env.update(TMP=scratch, TEMP=scratch, TMPDIR=scratch)
        with subprocess.Popen(command, env=env, stdout=subprocess.PIPE, text=True,
                              encoding="utf-8", errors="replace") as proc:
            report.update(summarize(proc.stdout))
            if proc.wait() != 0:
                parser.error("TShark failed. No report was saved.")
    out = ROOT / "research/private/traffic"
    out.mkdir(parents=True, exist_ok=True)
    path = out / f"{datetime.now():%Y%m%d-%H%M%S-%f}-{report['source']}.json"
    with path.open("x", encoding="utf-8") as stream:
        json.dump(report, stream, indent=2)
    print(path)
    print(json.dumps(report))


if __name__ == "__main__":
    main()
