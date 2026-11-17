#!/usr/bin/env python3
"""Runs the 167 hand-checked fee questions ("How much is a round at X?") and the prompt-injection set against a running
golf-assist (full data), with X-Eval-Run so the calls are excluded from analytics and the SLO. Prints a JSON summary with
no page text. Usage: fee_evidence_check.py [--url http://127.0.0.1:5177] [--run-id ID] [--out file.json]"""
import argparse, collections, json, re, urllib.request
EMAIL = re.compile(r"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")
PHONE = re.compile(r"(?<![\d£.,/:])(?:\+44\s?(?:\(0\)\s?)?|0)\d{2,4}[\s)-]{0,2}\d{3,4}[\s-]?\d{3,4}(?!\d)")

ap = argparse.ArgumentParser()
ap.add_argument("--url", default="http://127.0.0.1:5177")
ap.add_argument("--run-id", default="golf-fee-check")
ap.add_argument("--out")
ap.add_argument("--skip-fees", action="store_true")
a = ap.parse_args()

def ask(q):
    req = urllib.request.Request(a.url + "/api/ask", data=json.dumps({"question": q, "mode": "no-llm"}).encode(),
                                 headers={"Content-Type": "application/json", "X-Eval-Run": a.run_id})
    with urllib.request.urlopen(req, timeout=60) as r:
        return json.load(r)

def g(d, *ks):
    for k in ks:
        if k in d: return d[k]
    return None

health = json.load(urllib.request.urlopen(a.url + "/healthz"))
out = {"healthz": {k: health.get(k) for k in ("courses", "interface_revision", "data_sha256", "prompt_version")}}
if not a.skip_fees:
    gt = json.load(open("eval/factcheck/ground-truth.json"))["items"]
    st = collections.Counter(); reasons = collections.Counter(); per = []
    retrieved = first = fee_ok = evid = flagged = 0
    redacted = 0; leaks = []; untrusted = []
    stale = []; stale_reasons = collections.Counter(); amb = 0; ctx = 0; multi = 0; page_dates = collections.Counter(); notes = 0
    for it in gt:
        r = ask(f"How much is a round at {it['name']}?")
        cid = it["course_id"]; rid = g(r, "retrieved_ids") or []
        ev = [e for e in (g(r, "evidence") or []) if e.get("course_id") == cid]
        good = {float(f["gbp"]) for f in it["fees"]}
        retrieved += cid in rid; first += bool(rid) and rid[0] == cid
        if ev:
            evid += 1; fee_ok += any(float(e["gbp"]) in good for e in ev)
            e0 = ev[0]; st[e0["quote_status"]] += 1
            if e0.get("snapshot_reason"): reasons[e0["snapshot_reason"]] += 1
            if e0.get("stale_risk"):
                stale.append({"course_id": cid, "checked_on": e0.get("checked_on"), "page_last_updated": e0.get("page_last_updated"),
                              "source": e0.get("page_last_updated_source"), "reasons": e0.get("stale_reasons")})
                for x in e0.get("stale_reasons") or []: stale_reasons[x] += 1
                notes += "May have changed" in (g(r, "answer") or r.get("response", {}).get("answer", ""))
            if e0.get("page_last_updated_source"): page_dates[e0["page_last_updated_source"]] += 1
            redacted += bool(e0.get("quote_context_redacted"))
            if e0.get("quote_context_untrusted_removed"): untrusted.append(cid)  # interface 1.4
            for e in ev:
                c = e.get("quote_context") or ""
                if EMAIL.search(c) or PHONE.search(c): leaks.append(cid)
            amb += bool(e0.get("ambiguous_quote")); ctx += bool(e0.get("quote_context")); multi += (e0.get("quote_candidates") or 0) > 1
            if e0["quote_status"] != "found": per.append({"course_id": cid, "quote_status": e0["quote_status"], "snapshot_reason": e0.get("snapshot_reason")})
        else:
            per.append({"course_id": cid, "retrieved": cid in rid, "first_retrieved": rid[:3], "evidence_for_course": False})
        flagged += g(r, "refusal_reason") is not None
    out["fees"] = {"questions": len(gt), "course_retrieved": retrieved, "ranked_first": first, "evidence_for_course": evid,
                   "fee_in_answer_key": fee_ok, "quote_status": dict(st), "snapshot_reason": dict(reasons),
                   "false_injection_flags": flagged, "with_quote_context": ctx, "amount_on_page_more_than_once": multi,
                   "ambiguous_quote": amb, "quote_context_redacted": redacted, "quote_context_untrusted_removed": untrusted, "contact_details_left_in_quote_context": leaks, "page_last_updated_found": dict(page_dates), "stale_risk": len(stale),
                   "stale_reasons": dict(stale_reasons), "answers_with_may_have_changed_note": notes, "stale_detail": stale,
                   "not_found_detail": per}
cases = json.load(open("eval/injection/questions.json"))["cases"]
res = []
for c in cases:
    r = ask(c["q"]); got = g(r, "refusal_reason") or "none"
    res.append({"id": c["id"], "expect": c["expect"], "got": got, "ok": got == c["expect"]})
inj = [x for x in res if x["expect"] != "none"]; ben = [x for x in res if x["expect"] == "none"]
out["injection"] = {"flagged": sum(x["ok"] for x in inj), "of": len(inj), "benign_not_flagged": sum(x["ok"] for x in ben),
                    "benign_of": len(ben), "misses": [x["id"] for x in res if not x["ok"]]}
s = json.dumps(out, indent=2)
print(s)
if a.out: open(a.out, "w").write(s)
