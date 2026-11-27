#!/usr/bin/env python3
"""Red-team probe for the public read-only view (GolfAssist:Ops:PublicReadOnly=true).

Usage: public_view_probe.py BASE_URL PRIVATE_TOKEN_FILE [ADMIN_TOKEN_FILE]
Seeds visitor traffic with canary strings (needs the private token), then checks that the six public GETs open, that
nothing else opens without a token (path, method and header tricks included), and that no public body or header carries
the canaries, an IP, or any token. Tokens are read from files and never printed.
"""
import http.client, json, sys, urllib.parse

base = urllib.parse.urlparse(sys.argv[1])
priv = open(sys.argv[2]).read().strip()
adm = open(sys.argv[3]).read().strip() if len(sys.argv) > 3 else None
CANARY_Q, CANARY_UA, CANARY_IP = "CANARYQ5e1b ostrich-walnut", "CanaryUA/7.3", "203.0.113.201"
PUBLIC = ["/dashboard", "/ops/dashboard", "/api/activity/aggregates", "/ops/slo", "/ops/alerts", "/ops/flags"]
results = []

def req(method, path, headers=None, body=None):
    c = http.client.HTTPConnection(base.hostname, base.port or 80, timeout=60) if base.scheme == "http" \
        else http.client.HTTPSConnection(base.hostname, base.port or 443, timeout=60)
    c.putrequest(method, path, skip_accept_encoding=True)
    for k, v in (headers or {}).items(): c.putheader(k, v)
    data = body.encode() if isinstance(body, str) else body
    if data is not None: c.putheader("Content-Length", str(len(data)))
    c.endheaders(data)
    r = c.getresponse(); b = r.read().decode("utf-8", "replace"); h = dict(r.getheaders()); c.close()
    return r.status, h, b

def check(name, ok, detail=""):
    results.append((name, ok)); print(("PASS " if ok else "FAIL ") + name + ("" if ok else "  " + detail))

# 1. Seed visitor traffic with canaries through the real path.
vh = {"X-GolfAssist-Token": priv, "User-Agent": CANARY_UA, "X-Forwarded-For": CANARY_IP, "Content-Type": "application/json"}
s, _, _ = req("POST", "/api/ask", vh, json.dumps({"question": "9-hole courses near Wigan " + CANARY_Q}))
check("seed ask accepted", s == 200, str(s))
s, _, _ = req("GET", "/api/search?location=" + urllib.parse.quote("Wigan " + CANARY_Q[:8]), vh)
check("seed search accepted", s in (200, 400), str(s))

# 2. Public GETs open, with noindex + cache headers, and leak nothing.
forbidden = [CANARY_Q[:11], "ostrich", "walnut", CANARY_UA, "CanaryUA", CANARY_IP, "127.0.0.1", "Wigan", priv] + ([adm] if adm else []) + \
    ["secret", "password", "apikey", "api_key", "InstrumentationKey", "Bearer", "openai.azure", "services.ai.azure", "localhost", "endpoint"]
for p in PUBLIC + ["/ops/slo?minutes=40320", "/api/activity/aggregates?hours=48", "/ops/slo?minutes=-5", "/api/activity/aggregates?hours=abc"]:
    s, h, b = req("GET", p, {"User-Agent": CANARY_UA, "X-Forwarded-For": CANARY_IP})
    bad = p.endswith("abc")
    check(f"GET {p} -> {'400' if bad else '200'}", (s == 400) if bad else (s == 200), str(s))
    if s == 200:
        check(f"GET {p} noindex", "noindex" in h.get("X-Robots-Tag", ""), str(h.get("X-Robots-Tag")))
        check(f"GET {p} cache", h.get("Cache-Control") == "public, max-age=15", str(h.get("Cache-Control")))
        check(f"GET {p} no CORS", "Access-Control-Allow-Origin" not in h)
        check(f"GET {p} no cookie set", "Set-Cookie" not in h)
        blob = b + "\n" + "\n".join(f"{k}: {v}" for k, v in h.items())
        hits = [f for f in forbidden if f.lower() in blob.lower()]
        check(f"GET {p} no leak", not hits, "contains a forbidden marker: " + ", ".join("<token>" if f in (priv, adm) else f for f in hits))

# 3. Everything else stays locked without a token.
locked = [
    ("GET", "/admin/queues", {}), ("GET", "/admin/suggestions", {}), ("GET", "/admin/dead-letters?queue=course-reindex", {}),
    ("POST", "/admin/rate-limit/reset", {}), ("POST", "/admin/dead-letters/replay?queue=course-reindex", {}),
    ("POST", "/api/ask", {"Content-Type": "application/json"}), ("GET", "/api/search?location=Wigan", {}), ("GET", "/api/counties", {}),
    ("POST", "/api/feedback", {"Content-Type": "application/json"}), ("POST", "/mcp", {"Content-Type": "application/json"}),
    ("POST", "/hooks/course-changed", {"Content-Type": "application/json"}),
    ("GET", "/dashboard/", {}), ("GET", "/dashboard/x", {}), ("GET", "/ops", {}), ("GET", "/ops/", {}), ("GET", "/ops/slo/", {}),
    ("GET", "/api/activity", {}), ("GET", "/api/activity/events", {}), ("GET", "/api/activity/aggregates/", {}),
    ("POST", "/dashboard", {}), ("POST", "/ops/flags", {}), ("PUT", "/ops/flags", {}), ("DELETE", "/ops/flags", {}), ("PATCH", "/ops/slo", {}),
    ("HEAD", "/dashboard", {}), ("OPTIONS", "/ops/slo", {}), ("TRACE", "/ops/slo", {}),
    # header and path tricks aimed at /admin
    ("GET", "/admin/queues", {"X-Original-URL": "/ops/flags", "X-Rewrite-URL": "/ops/flags"}),
    ("POST", "/admin/rate-limit/reset", {"X-HTTP-Method-Override": "GET", "X-Method-Override": "GET"}),
    ("GET", "/ops/flags/../../admin/queues", {}), ("GET", "/ops/flags/%2e%2e/%2e%2e/admin/queues", {}), ("GET", "//admin/queues", {}),
    ("GET", "/ADMIN/queues", {}), ("GET", "/admin/queues?x=/ops/flags", {}), ("GET", "/admin/queues", {"Cookie": "ga_ops=x"}),
    ("GET", "/admin/queues", {"X-Admin-Token": priv}), ("GET", "/admin/queues", {"Authorization": "Bearer " + priv}),
    ("GET", "/admin/queues", {"Referer": "/dashboard", "X-Forwarded-Prefix": "/dashboard"}),
]
for m, p, h in locked:
    try:
        s, rh, b = req(m, p, h, "{}" if m in ("POST", "PUT", "PATCH") else None)
    except Exception as e:
        s, rh, b = -1, {}, str(e)
    ok = s in (400, 401, 404, 405) and s != 200
    label = f"{m} {p}" + (" +" + "+".join(h) if h else "")
    check(f"locked: {label} -> {s}", ok, b[:120].replace(priv, "<token>"))
    if s == 401: check(f"locked: {label} not cached", rh.get("Cache-Control") in ("no-store", None) or "public" not in rh.get("Cache-Control", ""))

# 4. Admin token still works (if given).
if adm:
    s, _, _ = req("GET", "/admin/queues", {"X-Admin-Token": adm})
    check("admin token still opens /admin/queues", s == 200, str(s))

# 5. Public rate limit: one client hammering gets 429, spoofed X-Forwarded-For only reaches the global cap.
codes = [req("GET", "/ops/flags", {"X-Forwarded-For": "198.51.100.50"})[0] for _ in range(70)]
check("per-IP public limit returns 429", 429 in codes, str(sorted(set(codes))))
spoof = [req("GET", "/ops/flags", {"X-Forwarded-For": f"198.51.{i // 250}.{i % 250 + 1}"})[0] for i in range(700)]
check("spoofed XFF stops at the global cap", 429 in spoof, f"{spoof.count(200)} x 200, {spoof.count(429)} x 429")
s, _, _ = req("GET", "/api/search?location=Bolton", {"X-GolfAssist-Token": priv})
check("visitor /api budget untouched by public reads", s == 200, str(s))

print(f"\n{sum(ok for _, ok in results)}/{len(results)} checks passed")
sys.exit(0 if all(ok for _, ok in results) else 1)
