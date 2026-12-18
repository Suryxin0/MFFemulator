"""Archive the public MARVEL Future Fight probability guide, without logging in.

Uses only the published guide index and its visible leaf pages. The raw
snapshot and structured tables are evidence, not a gameplay configuration.
"""
from __future__ import annotations

import argparse
import gzip
import hashlib
import json
import re
import time
from datetime import datetime, timezone
from html.parser import HTMLParser
from pathlib import Path
from urllib.parse import urlsplit
from urllib.request import Request, urlopen


GUIDE = "https://guide.netmarble.com/mherosgb"
MAX_BYTES = 48 * 1024 * 1024
HEADERS = {"User-Agent": "Mozilla/5.0", "Accept-Language": "zh-CN,zh;q=0.9,en;q=0.4"}
PRIORITY = (75, 76, 87, 86, 78)
LEAF = re.compile(r'\{"menuId":\d+,"parentMenuId":\d+,"dispOrder":\d+,"depth":3,')
FLIGHT = re.compile(r'<script>self\.__next_f\.push\((\[.*?\])\)</script>', re.S)


def menu_index(html: str) -> list[dict]:
    chunks = (json.loads(match[1]) for match in FLIGHT.finditer(html))
    payload = "".join(x[1] for x in chunks if len(x) > 1 and isinstance(x[1], str))
    entries = {}
    for match in LEAF.finditer(payload):
        row, _ = json.JSONDecoder().raw_decode(payload[match.start():])
        if row["isDisp"] and not row["isDeleted"] and row["locale"] == "ZH_CN":
            ident = row["menuId"]
            entry = {k: row[k] for k in ("menuId", "parentMenuId", "menuTitle", "contentsType")}
            if ident in entries and entries[ident] != entry:
                raise ValueError(f"conflicting menu {ident}")
            entries[ident] = entry
    if not entries or not set(PRIORITY) <= entries.keys():
        raise ValueError("guide index is incomplete or not Simplified Chinese")
    return list(entries.values())


class GuideTables(HTMLParser):
    """Parse only visible guide content; preserve labels, notes, spans and row text."""

    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.depth = 0
        self.found = False
        self.context: dict[str, str] = {}
        self.tables: list[dict] = []
        self.notes: list[str] = []
        self.table = None
        self.row = None
        self.cell = None
        self.text: list[str] | None = None
        self.text_tag = ""

    def handle_starttag(self, tag, attrs):
        fields = dict(attrs)
        if tag == "div":
            if self.depth:
                self.depth += 1
            elif fields.get("id") == "guideContent":
                self.found, self.depth = True, 1
        if not self.depth:
            return
        if tag == "table" and self.table is None:
            self.table = {"headings": list(self.context.values()), "rows": []}
        elif tag == "tr" and self.table is not None:
            self.row = []
        elif tag in {"th", "td"} and self.row is not None:
            self.cell = {k: fields[k] for k in ("rowspan", "colspan") if k in fields}
            self.cell["header"] = tag == "th"
            self.text, self.text_tag = [], tag
        elif self.table is None and self.text is None and (tag in {"h1", "h2", "h3", "h4", "h5", "h6", "p", "li"}):
            self.text, self.text_tag = [], tag
        elif tag == "br" and self.text is not None:
            self.text.append("\n")

    def handle_data(self, data):
        if self.depth and self.text is not None:
            self.text.append(data)

    def handle_endtag(self, tag):
        if not self.depth:
            return
        if tag == self.text_tag and self.text is not None:
            text = " ".join("".join(self.text).split())
            self.text, self.text_tag = None, ""
            if tag in {"th", "td"} and self.cell is not None and self.row is not None:
                self.cell["text"] = text
                self.row.append(self.cell)
                self.cell = None
            elif tag.startswith("h") and text:
                for deeper in tuple(self.context):
                    if deeper > tag:
                        del self.context[deeper]
                self.context[tag] = text
            elif text:
                self.notes.append(text)
        if tag == "tr" and self.table is not None and self.row is not None:
            self.table["rows"].append(self.row)
            self.row = None
        elif tag == "table" and self.table is not None:
            self.tables.append(self.table)
            self.table = None
        if tag == "div":
            self.depth -= 1


def get(url: str) -> tuple[bytes, dict]:
    with urlopen(Request(url, headers=HEADERS), timeout=30) as rsp:
        final = urlsplit(rsp.geturl())
        requested = urlsplit(url)
        if (final.scheme, final.netloc, final.path) != ("https", "guide.netmarble.com", requested.path):
            raise ValueError("unexpected guide redirect")
        raw = rsp.read(MAX_BYTES + 1)
        if len(raw) > MAX_BYTES:
            raise ValueError("guide page exceeds collection budget")
        return raw, {"url": rsp.geturl(), "utc": datetime.now(timezone.utc).isoformat(),
                     "httpDate": rsp.headers.get("date"), "lastModified": rsp.headers.get("last-modified"),
                     "sha256": hashlib.sha256(raw).hexdigest(), "bytes": len(raw)}


def dump(path: Path, value: object):
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def run(output: Path, selected: list[int]):
    output.mkdir(parents=True, exist_ok=False)
    index, index_meta = get(f"{GUIDE}/65")
    (output / "index.html.gz").write_bytes(gzip.compress(index, mtime=0))
    menu = menu_index(index.decode("utf-8"))
    known = {x["menuId"]: x for x in menu}
    if set(selected) - known.keys():
        raise ValueError("one or more selected pages are not in the published menu")
    pages = selected or list(dict.fromkeys([*PRIORITY, *known]))
    report = {"kind": "current-public-guide-snapshot", "gameClientVersion": None,
              "locale": "ZH_CN", "index": index_meta, "menu": menu, "pages": []}
    for ident in pages:
        entry = known[ident]
        try:
            raw, meta = (index, index_meta) if ident == 65 else get(f"{GUIDE}/{ident}")
            source = f"{ident}.html.gz"
            (output / source).write_bytes(gzip.compress(raw, mtime=0))
            text = raw.decode("utf-8")
            title = re.search(r"<title>(.*?)</title>", text, re.S)
            if not title or not title[1].endswith("_" + entry["menuTitle"]):
                raise ValueError("response title differs from published menu")
            parsed = GuideTables()
            parsed.feed(text)
            if not parsed.found or parsed.depth:
                raise ValueError("visible guide content could not be parsed")
            count = sum(len(t["rows"]) for t in parsed.tables)
            dump(output / f"{ident}.json", {"entry": entry, "source": meta, "notes": parsed.notes, "tables": parsed.tables})
            result = entry | meta | {"file": source, "tables": len(parsed.tables), "rowsIncludingHeaders": count}
            print(ident, entry["menuTitle"], len(parsed.tables), count, flush=True)
        except (OSError, ValueError) as error:
            result = entry | {"error": str(error)}
            print(ident, type(error).__name__, flush=True)
        report["pages"].append(result)
        dump(output / "manifest.json", report)
        if ident != 65:
            time.sleep(0.25)
    return not any("error" in page for page in report["pages"])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--page", action="append", type=int, default=[], help="omit to archive all visible leaves")
    args = parser.parse_args()
    if not run(args.output, list(dict.fromkeys(args.page))):
        raise SystemExit("Some guide pages failed; see the manifest.")


if __name__ == "__main__":
    main()
