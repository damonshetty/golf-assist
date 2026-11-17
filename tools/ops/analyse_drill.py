#!/usr/bin/env python3
"""Summarise a drill from its k6 CSV and timeline: latency and outcome per phase (before / during / after the fault).
Usage: python3 tools/ops/analyse_drill.py ops/drills/<id>   -> prints a table and writes <id>/analysis.json"""
import csv, datetime, json, re, sys
d = sys.argv[1]
tl = {}
for line in open(f"{d}/timeline.log"):
    ts, msg = line.split(" ", 1)
    key = msg.split(":")[0].split(" (")[0].strip()
    tl.setdefault(key, datetime.datetime.fromisoformat(ts.replace("Z", "+00:00")))
inj = tl.get("FAULT INJECTED"); rem = tl.get("FAULT REMOVED"); mit = tl.get("MITIGATED"); det = next((v for k, v in tl.items() if k.startswith("DETECTED")), None)
rows = list(csv.DictReader(open(f"{d}/k6.csv")))
reqs = []
for r in rows:
    if r["metric_name"] != "http_req_duration": continue
    end = datetime.datetime.fromtimestamp(int(r["timestamp"]), datetime.timezone.utc)
    ms = float(r["metric_value"]); start = end - datetime.timedelta(milliseconds=ms)
    reqs.append({"scenario": r["scenario"], "start": start, "ms": ms, "status": r["status"]})
modes = [r for r in rows if r["metric_name"] == "checks" and r["check"] == "llm mode llm"]
def phase(t):
    if inj and t < inj: return "1-before"
    if rem and t >= rem: return "3-after"
    if mit and t >= mit: return "2b-during-mitigated"
    return "2a-during-unmitigated"
def pct(xs, q):
    xs = sorted(xs); return round(xs[max(0, -(-int(q * len(xs) * 1000) // 1000) - 1)], 1) if xs else None
out = {"detected_at": det.isoformat() if det else None, "mitigated_at": mit.isoformat() if mit else None,
       "injected_at": inj.isoformat() if inj else None, "removed_at": rem.isoformat() if rem else None,
       "time_to_detect_s": round((det - inj).total_seconds(), 2) if det and inj else None,
       "time_to_mitigate_s": round((mit - inj).total_seconds(), 2) if mit and inj else None, "phases": {}}
for sc in ("grounded", "llm"):
    for ph in sorted({phase(r["start"]) for r in reqs}):
        xs = [r["ms"] for r in reqs if r["scenario"] == sc and phase(r["start"]) == ph]
        if not xs: continue
        out["phases"][f"{sc}/{ph}"] = {"requests": len(xs), "p50_ms": pct(xs, .5), "p95_ms": pct(xs, .95), "max_ms": round(max(xs), 1),
            "over_15s": sum(1 for x in xs if x > 15000), "non_200": sum(1 for r in reqs if r["scenario"] == sc and phase(r["start"]) == ph and r["status"] != "200")}
out["llm_checks"] = {"mode_llm": sum(1 for m in modes if float(m["metric_value"]) == 1), "not_llm": sum(1 for m in modes if float(m["metric_value"]) == 0)}
out["total_requests"] = len(reqs); out["non_200"] = sum(1 for r in reqs if r["status"] != "200")
json.dump(out, open(f"{d}/analysis.json", "w"), indent=1)
print(json.dumps(out, indent=1))
