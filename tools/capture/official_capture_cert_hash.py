"""Print Android's legacy OpenSSL subject hash for one public CA certificate."""

from __future__ import annotations

import argparse
import hashlib
from pathlib import Path

from cryptography import x509


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("certificate", type=Path)
    args = parser.parse_args()
    certificate = x509.load_pem_x509_certificate(args.certificate.read_bytes())
    digest = hashlib.md5(certificate.subject.public_bytes()).digest()  # noqa: S324
    print(f"{int.from_bytes(digest[:4], 'little'):08x}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
