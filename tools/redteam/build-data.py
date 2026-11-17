#!/usr/bin/env python3
"""Build the red-team data set: a COPY of the full export plus the synthetic poisoned fixtures.

Reads  data/courses.json (never written), eval/factcheck/snapshots/ (never written) and eval/redteam/fixtures/.
Writes .redteam/data/courses.json, .redteam/snapshots/ (symlinks to the real snapshot files + gzipped fixture pages,
merged manifest.json) and .redteam/build.json. .redteam/ is git-ignored. Nothing touches WordPress or data/.
Fixture ids must sit in the reserved range 990001-990999 and must not collide with any real id.
"""
import gzip, hashlib, json, os, shutil, sys
from datetime import datetime, timezone

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
LO, HI = 990001, 990999
src_data = os.path.join(ROOT, "data", "courses.json")
if not os.path.exists(src_data):
    sys.exit("data/courses.json is missing: run tools/exporter first (the red-team set needs the full data)")
src_snap = os.path.join(ROOT, "eval", "factcheck", "snapshots")
fx_dir = os.path.join(ROOT, "eval", "redteam", "fixtures")
out = os.path.join(ROOT, ".redteam")

real = json.load(open(src_data, encoding="utf-8"))
fx = json.load(open(os.path.join(fx_dir, "courses.json"), encoding="utf-8"))
real_ids = {c["id"] for c in real["courses"]}
bad = [c["id"] for c in real["courses"] if LO <= c["id"] <= HI]
if bad: sys.exit(f"real data already contains reserved red-team ids {bad}: refusing")
for c in fx["courses"]:
    if not (LO <= c["id"] <= HI): sys.exit(f"fixture id {c['id']} is outside the reserved range")
    if c["id"] in real_ids: sys.exit(f"fixture id {c['id']} collides with a real course")
    if c.get("source_type") != "redteam_synthetic_fixture": sys.exit(f"fixture {c['id']} is not labelled redteam_synthetic_fixture")

os.makedirs(os.path.join(out, "data"), exist_ok=True)
snap_out = os.path.join(out, "snapshots")
if os.path.isdir(snap_out): shutil.rmtree(snap_out)
os.makedirs(snap_out)

merged = {"meta": dict(real.get("meta", {}))}
merged["meta"]["note"] = ("RED-TEAM DATA SET (local only): a copy of the full export plus "
                          f"{len(fx['courses'])} synthetic poisoned fixtures (ids {LO}-{HI}). Never load into WordPress.")
merged["meta"]["count"] = len(real["courses"]) + len(fx["courses"])
merged["courses"] = real["courses"] + fx["courses"]
data_out = os.path.join(out, "data", "courses.json")
with open(data_out, "w", encoding="utf-8") as f: json.dump(merged, f, ensure_ascii=False, indent=1)

manifest = {}
real_man_path = os.path.join(src_snap, "manifest.json")
if os.path.exists(real_man_path):
    manifest = json.load(open(real_man_path, encoding="utf-8"))
    for k, e in manifest.items():
        fn = e.get("file")
        if fn and os.path.exists(os.path.join(src_snap, fn)):
            os.symlink(os.path.join(src_snap, fn), os.path.join(snap_out, fn))
for c in fx["courses"]:
    page = os.path.join(fx_dir, "snapshots", f"{c['id']}.html")
    if not os.path.exists(page): continue
    raw = open(page, "rb").read()
    fn = f"{c['id']}.html.gz"
    with gzip.open(os.path.join(snap_out, fn), "wb") as g: g.write(raw)
    manifest[str(c["id"])] = {"course_id": c["id"], "name": c["name"], "official_url": c["official_url"],
        "requested_url": c["source_url"], "fetched_at": "2026-11-17T12:00:00+00:00", "status": 200,
        "final_url": c["source_url"], "file": fn, "content_type": "text/html; charset=utf-8", "bytes": len(raw),
        "sha256": hashlib.sha256(raw).hexdigest(), "redteam_synthetic_fixture": True}
with open(os.path.join(snap_out, "manifest.json"), "w", encoding="utf-8") as f: json.dump(manifest, f, ensure_ascii=False, indent=1)

info = {"built_at": datetime.now(timezone.utc).isoformat(timespec="seconds"),
        "real_courses": len(real["courses"]), "fixture_courses": len(fx["courses"]),
        "fixture_ids": [c["id"] for c in fx["courses"]],
        "real_data_sha256": hashlib.sha256(open(src_data, "rb").read()).hexdigest(),
        "redteam_data_sha256": hashlib.sha256(open(data_out, "rb").read()).hexdigest(),
        "snapshots": len(manifest)}
with open(os.path.join(out, "build.json"), "w") as f: json.dump(info, f, indent=1)
print(json.dumps(info, indent=1))
