#!/usr/bin/env python3
"""CI quality gate: compare an eval run against the committed baseline and fail on regression.

  python3 tools/eval/compare_baseline.py eval/results/ci.json [eval/baseline.json]

Rules (from eval/baseline.json "rules"):
  - "no_drop": metric must be >= baseline - tolerance (quality metrics)
  - "no_rise": metric must be <= baseline + tolerance (invented / forbidden fees: tolerance 0)
  - "max":     metric must be <= an absolute limit (latency; CI runners vary, so it is a ceiling, not a delta)
Also fails if the item count changed (the golden set must be re-baselined on purpose) or any built-in gate failed.
Exit code 0 = pass, 1 = regression, 2 = usage / missing data.
"""
import json, sys

def main(argv):
    if len(argv) < 2:
        print(__doc__); return 2
    run = json.load(open(argv[1]))
    base = json.load(open(argv[2] if len(argv) > 2 else "eval/baseline.json"))
    s, b = run["summary"], base["summary"]
    failures, rows = [], []
    for metric, rule in base["rules"].items():
        if metric not in s:
            failures.append(f"{metric}: missing from run"); continue
        v, kind, tol = s[metric], rule["kind"], rule.get("tolerance", 0)
        if kind == "no_drop":
            limit = b[metric] - tol; ok = v >= limit; desc = f">= {limit:g}"
        elif kind == "no_rise":
            limit = b[metric] + tol; ok = v <= limit; desc = f"<= {limit:g}"
        elif kind == "max":
            limit = rule["limit"]; ok = v <= limit; desc = f"<= {limit:g} (absolute)"
        else:
            failures.append(f"{metric}: unknown rule {kind}"); continue
        rows.append((metric, b.get(metric), v, desc, ok))
        if not ok: failures.append(f"{metric}: {v} not {desc} (baseline {b.get(metric)})")
    if s.get("items") != b.get("items"):
        failures.append(f"items: {s.get('items')} != baseline {b.get('items')} (re-baseline on purpose)")
    for g in run.get("gates", []):
        if not g.get("ok"): failures.append(f"built-in gate failed: {g['name']}")
    print(f"{'metric':<24}{'baseline':>10}{'run':>10}  rule")
    for m, bv, v, d, ok in rows:
        print(f"{m:<24}{bv!s:>10}{v!s:>10}  {d}  {'ok' if ok else 'REGRESSION'}")
    if failures:
        print("\nQUALITY GATE FAILED:"); [print(" -", f) for f in failures]; return 1
    print("\nquality gate passed"); return 0

if __name__ == "__main__":
    sys.exit(main(sys.argv))
