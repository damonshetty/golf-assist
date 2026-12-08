#!/usr/bin/env python3
"""CI prompt gate: compare a candidate prompt version's eval run with the current version's run on the same golden set.

  python3 tools/eval/compare_prompts.py current.json candidate.json

Both files come from `dotnet run --project eval/GolfAssist.Eval -- --mode azure-mock --prompt-version <v> --out <file>`
(the local Azure OpenAI stand-in: no key, no network, no spend). The candidate fails on:
  - any drop in a quality metric (recall, citation correctness, unknown accuracy, required text, guard adversarial,
    faithfulness, refusal accuracy, model answers served, prompt policy),
  - any rise in invented or forbidden fees,
  - a different golden item count (compare like with like),
  - any failed built-in gate in the candidate run (including the prompt policy rules).
Latency is not compared: both runs are on the same runner seconds apart, and the mock does not model it.
Exit code 0 = pass, 1 = regression, 2 = usage / missing data.
"""
import json, sys

HIGHER = ["recall", "citation_correctness", "unknown_accuracy", "required_text", "guard_adversarial",
          "faithfulness", "refusal_accuracy", "model_answer_rate", "prompt_policy"]
LOWER = ["invented_fees", "forbidden_fees"]

def main(argv):
    if len(argv) < 3:
        print(__doc__); return 2
    cur, cand = (json.load(open(p)) for p in argv[1:3])
    c, n = cur["summary"], cand["summary"]
    failures, rows = [], []
    for m in HIGHER + LOWER:
        if m not in c or m not in n or c[m] is None or n[m] is None:
            failures.append(f"{m}: missing from a run"); continue
        ok = n[m] >= c[m] if m in HIGHER else n[m] <= c[m]
        rows.append((m, c[m], n[m], ">=" if m in HIGHER else "<=", ok))
        if not ok: failures.append(f"{m}: {n[m]} vs current {c[m]}")
    if c.get("items") != n.get("items"):
        failures.append(f"items: candidate {n.get('items')} != current {c.get('items')}")
    for g in cand.get("gates", []):
        if not g.get("ok"): failures.append(f"candidate built-in gate failed: {g['name']}")
    for p in cand.get("prompt_policy", []):
        if not p.get("ok"): failures.append(f"prompt policy {p.get('rule')}: {p.get('detail')}")
    print(f"current   {c.get('prompt_version')} ({c.get('prompt_sha256', '')[:12]})")
    print(f"candidate {n.get('prompt_version')} ({n.get('prompt_sha256', '')[:12]})  mode {n.get('mode')}, model {n.get('model_id')}")
    print(f"{'metric':<22}{'current':>10}{'candidate':>11}  rule")
    for m, cv, nv, d, ok in rows:
        print(f"{m:<22}{cv!s:>10}{nv!s:>11}  {d} current  {'ok' if ok else 'REGRESSION'}")
    if failures:
        print("\nPROMPT GATE FAILED:"); [print(" -", f) for f in failures]; return 1
    print("\nprompt gate passed"); return 0

if __name__ == "__main__":
    sys.exit(main(sys.argv))
