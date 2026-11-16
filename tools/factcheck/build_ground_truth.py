#!/usr/bin/env python3
"""Write eval/factcheck/ground-truth.json: every hand re-checked fee in the export (the fact-check agent's answer key).
Usage: python3 tools/factcheck/build_ground_truth.py data/courses.json eval/factcheck/ground-truth.json"""
import json, sys
d = json.load(open(sys.argv[1]))
items = []
for c in d["courses"]:
    fees = [f for f in c["fees"] if f.get("is_hand_rechecked")]
    if not fees: continue
    items.append({
        "course_id": c["id"], "name": c["name"], "official_url": c.get("official_url"), "listing_url": c["listing_url"],
        "holes": c.get("holes", []), "status": c.get("status"),
        "fees": [{"gbp": f["gbp"], "kind": f["kind"], "covers": f.get("covers"), "season": f.get("season"),
                  "checked_on": f.get("checked_on"), "source_url": f.get("source_url")} for f in fees],
    })
out = {"generated_from": d["meta"].get("generated_on"), "note": "Hand re-checked visitor green fees (checked by a person on the club's own site, 2-8 Nov 2026). Answer key for the fact-check eval.",
       "courses": len(items), "fees": sum(len(i["fees"]) for i in items), "items": items}
json.dump(out, open(sys.argv[2], "w"), indent=1, ensure_ascii=False)
print(out["courses"], "courses,", out["fees"], "fees")
