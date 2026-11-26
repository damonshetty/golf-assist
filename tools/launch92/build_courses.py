#!/usr/bin/env python3
"""Build data/launch92/courses.json from the full gitignored export and ids.txt."""
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / "data" / "courses.json"
IDS = ROOT / "data" / "launch92" / "ids.txt"
OUT = ROOT / "data" / "launch92" / "courses.json"

def main() -> int:
    if not SRC.exists():
        print(f"missing {SRC} — export it with tools/exporter first", file=sys.stderr)
        return 1
    ids = {int(line.strip()) for line in IDS.read_text().splitlines() if line.strip() and not line.startswith("#")}
    payload = json.loads(SRC.read_text())
    courses = [c for c in payload["courses"] if int(c["id"]) in ids]
    found = {int(c["id"]) for c in courses}
    missing = sorted(ids - found)
    if missing:
        print(f"warning: {len(missing)} ids not in the export: {missing[:20]}", file=sys.stderr)
    out = {
        "meta": {
            **(payload.get("meta") or {}),
            "subset": "launch92",
            "count": len(courses),
            "source_count": payload.get("meta", {}).get("count"),
        },
        "courses": courses,
    }
    OUT.parent.mkdir(parents=True, exist_ok=True)
    OUT.write_text(json.dumps(out, indent=2, ensure_ascii=False) + "\n")
    print(f"wrote {OUT} ({len(courses)} courses)")
    return 0 if not missing else 2

if __name__ == "__main__":
    raise SystemExit(main())
