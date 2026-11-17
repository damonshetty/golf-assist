#!/usr/bin/env python3
"""Fault-injection TCP proxy for the failure drill (local only).

Sits between Golf Assist and the model backend (Ollama) so the drill can break *our* path to the model without
touching the shared Ollama service. Mode is read from a file on every new connection:
  pass      - forward bytes both ways (normal)
  refuse    - close the connection at once (backend down / connection reset)
  blackhole - accept and never answer (backend hung; the worst case for latency)
Usage: python3 tools/ops/chaos_proxy.py --listen 127.0.0.1:11500 --target 127.0.0.1:11434 --mode-file /tmp/chaos-mode
The mode applies to new AND already-open connections (pooled keep-alive connections included).
Every mode change seen is logged with a UTC timestamp (used for the drill timeline).
"""
import argparse, asyncio, datetime

ap = argparse.ArgumentParser()
ap.add_argument("--listen", default="127.0.0.1:11500")
ap.add_argument("--target", default="127.0.0.1:11434")
ap.add_argument("--mode-file", default="/tmp/chaos-mode")
a = ap.parse_args()
lh, lp = a.listen.rsplit(":", 1); th, tp = a.target.rsplit(":", 1)
last_mode = [None]

def now(): return datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="milliseconds")

def mode():
    try: m = open(a.mode_file).read().strip() or "pass"
    except FileNotFoundError: m = "pass"
    if m != last_mode[0]:
        print(f"{now()} mode={m}", flush=True); last_mode[0] = m
    return m

async def pipe(r, w):
    # The mode applies to connections that are already open too (drill 2 lesson: pooled keep-alive
    # connections kept working through the "fault", so the first drill-2 injection broke nothing).
    try:
        while (b := await r.read(65536)):
            m = last_mode[0]
            if m == "refuse": break
            if m == "blackhole": continue   # swallow: the peer waits for an answer that never comes
            w.write(b); await w.drain()
    except Exception: pass
    finally:
        try: w.close()
        except Exception: pass

async def handle(cr, cw):
    m = mode()
    if m == "refuse":
        cw.close(); return
    if m == "blackhole":
        try:
            while await cr.read(65536): pass   # swallow the request, never reply
        finally: cw.close()
        return
    try: tr, tw = await asyncio.open_connection(th, int(tp))
    except Exception: cw.close(); return
    await asyncio.gather(pipe(cr, tw), pipe(tr, cw))

async def main():
    srv = await asyncio.start_server(handle, lh, int(lp))
    print(f"{now()} chaos proxy {a.listen} -> {a.target}, mode file {a.mode_file}", flush=True); mode()
    async def watch():
        while True: mode(); await asyncio.sleep(0.5)
    asyncio.create_task(watch())
    async with srv: await srv.serve_forever()

asyncio.run(main())
