"""Prepare only hash-verified 12.4.1 BundleEach ZIPs for the local CDN routes.

No device or account access. Network is used only with --base-url and --name.
The version-bound BUNDLE_EACH TextAsset supplies names, hashes and both sizes.
"""

import argparse
import base64
import csv
import hashlib
import io
import json
import re
import time
import urllib.request
import zipfile
from pathlib import Path


CURRENT_BUNDLE_SHA256 = "623ff9bfa989b678086c1865f1ecafa50a8cf32b7991ca282919ee1e5dbad0a7"


def decode_catalog(encoded: bytes, source_sha256: str) -> dict:
    if source_sha256 != CURRENT_BUNDLE_SHA256:
        raise ValueError("The text bundle is not the pinned 12.4.1 source")
    text = base64.b64decode(encoded, validate=True).decode("utf-16-le")
    reader = csv.DictReader(io.StringIO(text), delimiter="\t")
    if reader.fieldnames != ["NAME", "HASH", "SIZE", "ZIP_SIZE", "SIMPLE_HASH"]:
        raise ValueError("Unexpected BUNDLE_EACH columns")
    entries, hashes = {}, set()
    for row in reader:
        name = row["NAME"]
        if not re.fullmatch(r"[A-Za-z0-9_.-]+", name) or name in {".", ".."}:
            raise ValueError("Invalid asset name")
        digest, simple = row["HASH"], row["SIMPLE_HASH"]
        if not all(re.fullmatch(r"[0-9A-F]{32}", value) for value in (digest, simple)):
            raise ValueError("Invalid resource hash")
        if name in entries or digest in hashes:
            raise ValueError("Duplicate BundleEach identity")
        size, zipped = int(row["SIZE"]), int(row["ZIP_SIZE"])
        if min(size, zipped) <= 0:
            raise ValueError("Invalid resource size")
        hashes.add(digest)
        entries[name] = {"name": name, "hash": digest, "simpleHash": simple,
                         "size": size, "zipSize": zipped}
    if not entries:
        raise ValueError("Empty resource index")
    return {"sourceVersion": "12.4.1", "bundleSha256": source_sha256, "entries": entries}


def extract_catalog(bundle: Path) -> dict:
    digest = hashlib.sha256(bundle.read_bytes()).hexdigest()
    if digest != CURRENT_BUNDLE_SHA256:
        raise ValueError("The text bundle is not the pinned 12.4.1 source")
    import UnityPy
    found = []
    for obj in UnityPy.load(str(bundle)).objects:
        if obj.type.name != "TextAsset":
            continue
        data = obj.read()
        if data.m_Name == "BUNDLE_EACH":
            found.append(data.m_Script.encode("utf-8", "surrogateescape")
                         if isinstance(data.m_Script, str) else bytes(data.m_Script))
    if len(found) != 1:
        raise ValueError("Expected exactly one BUNDLE_EACH TextAsset")
    return decode_catalog(found[0], digest)


def verify_zip(payload: bytes, row: dict) -> str:
    if len(payload) != row["zipSize"]:
        raise ValueError("ZIP size differs from the 12.4.1 index")
    with zipfile.ZipFile(io.BytesIO(payload)) as archive:
        files = [entry for entry in archive.infolist() if not entry.is_dir()]
        if len(files) != 1 or files[0].filename != row["name"] or files[0].file_size != row["size"]:
            raise ValueError("ZIP member name or size differs from the 12.4.1 index")
        # zipfile also validates the member CRC. Never extract archive paths.
        raw = archive.read(files[0])
        if hashlib.md5(raw).hexdigest().upper() != row["hash"]:
            raise ValueError("Asset MD5 differs from the 12.4.1 index")
    return hashlib.sha256(payload).hexdigest()


def save_json(path: Path, value: dict) -> None:
    payload = (json.dumps(value, ensure_ascii=False, indent=2) + "\n").encode("utf-8")
    if path.exists():
        original = path.read_bytes()
        if original == payload:
            return
        backup = path.with_name(path.name + f".before-{time.time_ns()}")
        backup.write_bytes(original)
    temp = path.with_name(path.name + ".tmp")
    temp.write_bytes(payload)
    temp.replace(path)


def prepare(catalog: dict, output: Path, zip_directory: Path | None = None,
            names: tuple[str, ...] = (), base_url: str | None = None) -> dict:
    if catalog.get("sourceVersion") != "12.4.1" or catalog.get("bundleSha256") != CURRENT_BUNDLE_SHA256:
        raise ValueError("Not a verified current resource index")
    if base_url and (not names or not re.match(r"^https?://", base_url)):
        raise ValueError("A download requires explicit asset names and an HTTP(S) BundleEach base URL")
    output.mkdir(parents=True, exist_ok=True)
    entries = catalog["entries"]
    selected = names or tuple(entries)
    if any(name not in entries for name in selected):
        raise ValueError("Unknown resource name")
    mapping, verified, failures = {}, [], []
    for name in selected:
        row = entries[name]
        filename = row["hash"] + ".zip"
        target = output / filename
        candidates = [target]
        if zip_directory:
            candidates.append(zip_directory / filename)
        source = next((path for path in candidates if path.is_file()), None)
        if source is None and not base_url:
            if names:
                failures.append({"name": name, "error": "ZIP not available locally"})
            continue
        try:
            if source is not None:
                payload = source.read_bytes()
                provenance = str(source.resolve())
            else:
                provenance = base_url.rstrip("/") + "/" + filename
                with urllib.request.urlopen(provenance, timeout=30) as response:
                    payload = response.read(row["zipSize"] + 1)
            sha256 = verify_zip(payload, row)
            if not target.exists():
                temp = target.with_suffix(".zip.tmp")
                temp.write_bytes(payload)
                temp.replace(target)
            mapping[filename] = filename
            verified.append({"name": name, "file": filename, "sha256": sha256, "source": provenance})
        except (OSError, ValueError, zipfile.BadZipFile, RuntimeError) as error:
            failures.append({"name": name, "error": type(error).__name__ + ": " + str(error)})
    # Preserve all previously verified resources, including earlier name batches.
    for name, row in entries.items():
        filename = row["hash"] + ".zip"
        path = output / filename
        if name not in selected and path.is_file():
            try:
                verify_zip(path.read_bytes(), row)
                mapping[filename] = filename
            except (OSError, ValueError, zipfile.BadZipFile, RuntimeError) as error:
                failures.append({"name": name, "error": type(error).__name__ + ": " + str(error)})
    report = {"sourceVersion": "12.4.1", "bundleSha256": catalog["bundleSha256"],
              "catalogCount": len(entries), "servedCount": len(mapping),
              "verified": verified, "failures": failures}
    save_json(output / "catalog.json", catalog)
    save_json(output / "manifest.json", mapping)
    save_json(output / "preparation-report.json", report)
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, required=True)
    parser.add_argument("--output-directory", type=Path, required=True)
    parser.add_argument("--zip-directory", type=Path)
    parser.add_argument("--name", action="append", default=[])
    parser.add_argument("--base-url")
    args = parser.parse_args()
    result = prepare(extract_catalog(args.bundle), args.output_directory, args.zip_directory,
                     tuple(args.name), args.base_url)
    print(json.dumps({k: v for k, v in result.items() if k != "verified"}, indent=2))
    raise SystemExit(1 if result["failures"] else 0)
