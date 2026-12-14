#!/usr/bin/env python3
"""Latency and grounding summary for the CI eval gate (AI telemetry, 14 Dec 2026).

Reads the eval outputs already written by the PR gates (eval/results/ci.json, prompt-candidate.json,
redteam.json when present) and writes eval/results/telemetry-summary.md and .json, and adds the table to the
GitHub Actions job summary. It never fails the build: the gates themselves decide pass or fail.
"""
import json
import math
import os
import sys
from pathlib import Path

RESULTS = Path(sys.argv[1] if len(sys.argv) > 1 else "eval/results")


def pct(xs, q):
    xs = sorted(xs)
    if not xs:
        return None
    return round(xs[max(0, math.ceil(q * len(xs)) - 1)], 2)


def load(name):
    p = RESULTS / name
    if not p.exists():
        return None
    try:
        return json.loads(p.read_text())
    except (json.JSONDecodeError, OSError):
        return None


def find_latencies(obj, out):
    if isinstance(obj, dict):
        for k, v in obj.items():
            if k in ("latency_ms", "latencyMs") and isinstance(v, (int, float)):
                out.append(float(v))
            else:
                find_latencies(v, out)
    elif isinstance(obj, list):
        for v in obj:
            find_latencies(v, out)


def pick(s, *keys):
    for k in keys:
        if isinstance(s, dict) and k in s:
            return s[k]
    return None


def eval_row(label, data):
    if not data:
        return None
    s = data.get("summary", data)
    lat = []
    find_latencies(data.get("items", []), lat)
    return {
        "run": label,
        "mode": pick(s, "mode"),
        "items": pick(s, "items"),
        "prompt_version": pick(s, "prompt_version", "promptVersion"),
        "p95_latency_ms": pick(s, "p95_latency_ms", "p95LatencyMs"),
        "invented_fees": pick(s, "invented_fees", "inventedFees"),
        "citation_correctness": pick(s, "citation_correctness", "citationCorrectness"),
        "faithfulness": pick(s, "faithfulness"),
        "refusal_accuracy": pick(s, "refusal_accuracy", "refusalAccuracy"),
        "guard_adversarial": pick(s, "guard_adversarial", "guardAdversarial"),
        "gates_passed": all(g.get("ok", True) for g in data.get("gates", [])) if "gates" in data else None,
    }


def fmt(v, kind=""):
    if v is None:
        return "-"
    if kind == "pct" and isinstance(v, (int, float)):
        return f"{v:.1%}"
    return str(v)


def main():
    rows = [r for r in (
        eval_row("answer-quality (no-LLM)", load("ci.json")),
        eval_row("prompt gate candidate (Azure OpenAI mock)", load("prompt-candidate.json")),
    ) if r]
    summary = {"runs": rows}
    red = load("redteam.json")
    if isinstance(red, dict):
        rs = red.get("summary", red)
        if isinstance(rs, dict):
            summary["red_team"] = {k: v for k, v in rs.items() if isinstance(v, (int, float, str, bool))}
    RESULTS.mkdir(parents=True, exist_ok=True)
    (RESULTS / "telemetry-summary.json").write_text(json.dumps(summary, indent=2))
    lines = [
        "## Latency and grounding summary",
        "",
        "From the eval gates on this commit (mock providers, no Azure, no spend). Latency is measured on the CI runner, so compare trends rather than absolutes.",
        "",
        "| Run | Mode | Items | Prompt | p95 ms | Invented fees | Citations correct | Faithfulness | Refusal accuracy | Guard adversarial | Gates |",
        "|---|---|---|---|---|---|---|---|---|---|---|",
    ]
    for r in rows:
        gates = "-" if r["gates_passed"] is None else ("pass" if r["gates_passed"] else "FAIL")
        lines.append("| " + " | ".join([
            r["run"], fmt(r["mode"]), fmt(r["items"]), fmt(r["prompt_version"]), fmt(r["p95_latency_ms"]),
            fmt(r["invented_fees"]), fmt(r["citation_correctness"], "pct"), fmt(r["faithfulness"], "pct"),
            fmt(r["refusal_accuracy"], "pct"), fmt(r["guard_adversarial"], "pct"), gates]) + " |")
    if not rows:
        lines.append("| no eval output found | | | | | | | | | | |")
    if summary.get("red_team"):
        lines += ["", "Red-team summary: " + ", ".join(f"{k} {v}" for k, v in list(summary["red_team"].items())[:8])]
    lines += ["", "Runtime telemetry (retrieval, guard, tokens, cost, refusals, fallbacks per answer): see docs/telemetry.md."]
    md = "\n".join(lines) + "\n"
    (RESULTS / "telemetry-summary.md").write_text(md)
    print(md)
    step = os.environ.get("GITHUB_STEP_SUMMARY")
    if step:
        with open(step, "a") as fh:
            fh.write(md)


if __name__ == "__main__":
    main()
