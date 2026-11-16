#!/usr/bin/env python3
"""Snapshot the official price pages behind the hand re-checked fees, politely, for a reproducible fact-check eval.

- Only the club's own site: the fee's source_url, used only when its host matches the listing's official_url host
  (www. ignored); otherwise the official_url itself.
- robots.txt is read first (urllib.robotparser) for our user agent; disallowed pages are recorded, not fetched.
- One request at a time, at least DELAY seconds apart; 15 s timeout; 1 MB cap; redirects followed only on the same host.
- Writes <out>/<course_id>.html (or .pdf) and <out>/manifest.json. Snapshots are git-ignored (third-party pages).
Usage: python3 tools/factcheck/snapshot.py data/courses.json eval/factcheck/snapshots [--delay 3]
"""
import gzip, hashlib, json, os, sys, time, urllib.parse, urllib.request, urllib.robotparser, datetime

UA = "GolfAssistBot/0.1 (directory fact re-check; one page per course; contact via the directory)"
DELAY = 3.0
if "--delay" in sys.argv: DELAY = float(sys.argv[sys.argv.index("--delay") + 1])
src, out = sys.argv[1], sys.argv[2]
os.makedirs(out, exist_ok=True)
data = json.load(open(src))
last = [0.0]

def host(u): return (urllib.parse.urlparse(u).hostname or "").lower().removeprefix("www.")

class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *a, **k): return None
opener = urllib.request.build_opener(NoRedirect)

def get(url):
    wait = DELAY - (time.time() - last[0])
    if wait > 0: time.sleep(wait)
    last[0] = time.time()
    req = urllib.request.Request(url, headers={"User-Agent": UA, "Accept": "text/html,application/pdf;q=0.9,*/*;q=0.5"})
    try:
        r = opener.open(req, timeout=15)
        return r.status, r.headers, r.read(1024 * 1024)
    except urllib.error.HTTPError as e:
        return e.code, e.headers, b""
    except Exception as e:
        return None, {}, repr(e)[:200].encode()

robots = {}
def allowed(url):
    p = urllib.parse.urlparse(url); key = f"{p.scheme}://{p.netloc}"
    if key not in robots:
        rp = urllib.robotparser.RobotFileParser()
        code, _, body = get(key + "/robots.txt")
        if code == 200: rp.parse(body.decode("utf-8", "replace").splitlines())
        elif code in (401, 403): rp.parse(["User-agent: *", "Disallow: /"])
        else: rp.parse([])
        robots[key] = rp
    return robots[key].can_fetch(UA, url)

manifest_path = os.path.join(out, "manifest.json")
manifest = json.load(open(manifest_path)) if os.path.exists(manifest_path) else {}
targets = [c for c in data["courses"] if any(f.get("is_hand_rechecked") for f in c["fees"])]
print(f"{len(targets)} courses with hand re-checked fees", flush=True)
for i, c in enumerate(targets, 1):
    cid = str(c["id"])
    if cid in manifest and manifest[cid].get("status") == 200: continue
    off = c.get("official_url")
    fee = next(f for f in c["fees"] if f.get("is_hand_rechecked"))
    url = fee.get("source_url") if fee.get("source_url") and off and host(fee["source_url"]) == host(off) else off
    rec = {"course_id": c["id"], "name": c["name"], "official_url": off, "requested_url": url,
           "fetched_at": datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds")}
    if not url:
        rec.update(status=None, error="no official url"); manifest[cid] = rec; continue
    if not allowed(url):
        rec.update(status=None, error="disallowed by robots.txt"); manifest[cid] = rec; print(i, cid, "robots", flush=True); continue
    code, headers, body = get(url); final = url; hops = 0
    while code in (301, 302, 303, 307, 308) and hops < 3:
        loc = urllib.parse.urljoin(final, headers.get("Location", ""))
        if host(loc) != host(off): rec["error"] = "redirect leaves the club's site: " + loc; break
        if not allowed(loc): rec["error"] = "redirect target disallowed by robots.txt"; break
        final = loc; hops += 1; code, headers, body = get(final)
    rec.update(status=code, final_url=final)
    if code == 200 and body:
        ctype = (headers.get("Content-Type") or "").lower()
        ext = "pdf" if "pdf" in ctype or body[:4] == b"%PDF" else "html"
        fn = f"{cid}.{ext}.gz"
        with gzip.open(os.path.join(out, fn), "wb") as fh: fh.write(body)
        rec.update(file=fn, content_type=ctype, bytes=len(body), sha256=hashlib.sha256(body).hexdigest())
    elif code != 200 and "error" not in rec:
        rec["error"] = f"HTTP {code}" if code else body.decode("utf-8", "replace")
    manifest[cid] = rec
    print(i, cid, code, rec.get("error", ""), flush=True)
    if i % 10 == 0: json.dump(manifest, open(manifest_path, "w"), indent=1)
json.dump(manifest, open(manifest_path, "w"), indent=1)
ok = sum(1 for r in manifest.values() if r.get("status") == 200)
print(f"done: {ok}/{len(manifest)} pages saved", flush=True)
