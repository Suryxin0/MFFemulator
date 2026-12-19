"""Project the uniform portion of a 12.4.1 shop snapshot; never export PlayerPrefs."""
import argparse
import base64
import hashlib
import json
import tarfile
from collections import Counter
from pathlib import Path
from tempfile import NamedTemporaryFile
from urllib.parse import unquote
import xml.etree.ElementTree as ET

FIELDS = {
    1: "id", 2: "cate", 3: "icon", 4: "pT", 5: "pID", 6: "price", 7: "pS",
    8: "streak", 9: "dbq", 10: "AOS", 11: "fB", 12: "fBT", 13: "cID", 14: "rVG",
    15: "vVG", 16: "sug", 17: "sell", 18: "vis", 19: "sort", 20: "lbc", 21: "requestId",
    22: "st", 23: "et", 24: "bT", 25: "bV", 26: "bQ", 27: "gT", 28: "gV", 29: "gQ",
    30: "cG", 31: "tT", 32: "tV", 33: "tQ", 34: "tMM", 35: "lG", 36: "bID",
    37: "fpp", 38: "sst", 39: "set", 40: "filterType", 41: "filterValue", 42: "mQ",
    43: "resetT", 44: "resetV", 45: "visualType",
}


def build(rows, shop_version, source_hash, uniforms):
    known = {row["group"] for row in uniforms["upgrades"].values() if row["grade"] == 1}
    goods = {}
    for row in rows:
        if row.get(27) != 700 or row.get(2) != 7:
            continue
        if row[1] <= 0 or row[1] in goods or row[28] <= 0 or row[29] != 1:
            raise ValueError("invalid/duplicate uniform goods identity")
        result = {FIELDS[k]: v.decode("utf-8") if isinstance(v, bytes) else v
                  for k, v in row.items() if k in FIELDS}
        # Preserve non-cash routes as separate goods; never coerce them into
        # crystal goods (or carry over the old project's local overrides).
        result["hasGrowthRules"] = row[28] in known
        goods[row[1]] = result
    if not goods:
        raise ValueError("snapshot has no uniform goods")
    return {"sourceVersion": uniforms["sourceVersion"], "shopVersion": shop_version,
            "sourceSha256": source_hash, "goods": dict(sorted(goods.items()))}


def read_preferences(archive, names):
    with tarfile.open(archive, "r:*") as tar:
        members = [m for m in tar if m.isfile() and
                   m.name.endswith("/shared_prefs/com.netmarble.mherosgb.v2.playerprefs.xml")]
        if len(members) != 1:
            raise ValueError("expected one PlayerPrefs member")
        root = ET.parse(tar.extractfile(members[0])).getroot()
    return {n.get("name"): n.text or n.get("value") for n in root if n.get("name") in names}


def decode_cache(value):
    import msgpack

    encoded = unquote(value)
    raw = base64.b64decode(encoded + "=" * (-len(encoded) % 4), validate=True)
    return msgpack.unpackb(raw, raw=True, strict_map_key=False)[1], hashlib.sha256(raw).hexdigest()


def read_snapshot(archive, source_version):
    prefs = read_preferences(archive, {"PATCH_VERSION", "SHOP_VERSION", "SHOP_DATA"})
    if prefs["PATCH_VERSION"] != source_version or not prefs["SHOP_VERSION"].isdigit():
        raise ValueError("snapshot version does not match the rules")
    # The MessagePack object is a single map containing one array of goods.
    rows, digest = decode_cache(prefs["SHOP_DATA"])
    return rows, prefs["SHOP_VERSION"], digest


def extract(archive, uniform_path, out):
    uniforms = json.loads(uniform_path.read_text(encoding="utf-8"))
    rows, version, digest = read_snapshot(archive, uniforms["sourceVersion"])
    result = build(rows, version, digest, uniforms)
    data = (json.dumps(result, ensure_ascii=False, separators=(",", ":")) + "\n").encode()
    out.parent.mkdir(parents=True, exist_ok=True)
    with NamedTemporaryFile(dir=out.parent, delete=False) as staged:
        staged.write(data)
        path = Path(staged.name)
    try:
        path.replace(out)
    finally:
        path.unlink(missing_ok=True)
    print(result["shopVersion"], len(result["goods"]), hashlib.sha256(data).hexdigest())
    print(Counter(x.get("pT") for x in result["goods"].values()))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", type=Path, required=True)
    parser.add_argument("--uniforms", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    extract(args.archive, args.uniforms, args.output)
