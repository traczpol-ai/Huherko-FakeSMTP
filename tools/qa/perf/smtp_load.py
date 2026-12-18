#!/usr/bin/env python3
"""SMTP load generator with exact accounting (stage 7, scenario C).

Every message carries a unique id in its subject. After the run the application's own API is asked which ids it holds,
so received / stored / lost / duplicated are computed from data, not from the client's impression. 421 (connection
limit) replies are retried with back-off and counted separately: a refused-and-retried message is not a loss.
"""
import argparse
import collections
import json
import smtplib
import statistics
import sys
import threading
import time
import uuid

sys.path.insert(0, __file__.rsplit("/", 2)[0])
from harness import Api, make_message  # noqa: E402


def percentile(values, p):
    if not values:
        return None
    values = sorted(values)
    return values[min(len(values) - 1, int(round(p / 100 * (len(values) - 1))))]


def run(host, port, connections, per_connection, size_kb, api: Api | None, run_id=None, deadline=None):
    run_id = run_id or uuid.uuid4().hex[:8]
    body = ("x" * 80 + "\n") * max(1, size_kb * 1024 // 81)
    lat, lock = [], threading.Lock()
    stats = collections.Counter()
    acked = []

    def worker(w):
        for i in range(per_connection):
            if deadline and time.time() > deadline:
                return
            ident = f"{run_id}-{w:03d}-{i:05d}"
            msg = make_message(subject=f"LOAD {ident}", text=body, message_id=f"<{ident}@load.test>")
            for attempt in range(8):
                t0 = time.perf_counter()
                try:
                    with smtplib.SMTP(host, port, timeout=60) as c:
                        c.send_message(msg)
                    dt = time.perf_counter() - t0
                    with lock:
                        lat.append(dt); acked.append(ident); stats["acked"] += 1
                    break
                except smtplib.SMTPConnectError as e:
                    with lock: stats["refused_421"] += 1
                    time.sleep(0.05 * (attempt + 1))
                except Exception as e:
                    with lock: stats["errors"] += 1; stats["last_error"] = repr(e)[:120]
                    time.sleep(0.05 * (attempt + 1))
            else:
                with lock: stats["gave_up"] += 1

    t0 = time.time()
    threads = [threading.Thread(target=worker, args=(w,)) for w in range(connections)]
    [t.start() for t in threads]
    [t.join() for t in threads]
    wall = time.time() - t0
    result = {"run_id": run_id, "connections": connections, "messages_attempted": connections * per_connection, "size_kb": size_kb,
              "acked": stats["acked"], "refused_421_retried": stats["refused_421"], "client_errors": stats["errors"],
              "gave_up": stats["gave_up"], "wall_seconds": round(wall, 2),
              "throughput_msg_per_s": round(stats["acked"] / wall, 1) if wall else None,
              "latency_ms": {"p50": None, "p95": None, "p99": None, "max": None}}
    if lat:
        result["latency_ms"] = {k: round(percentile(lat, p) * 1000, 1) for k, p in (("p50", 50), ("p95", 95), ("p99", 99))}
        result["latency_ms"]["max"] = round(max(lat) * 1000, 1)
    if api is not None:
        stored = collections.Counter()
        page = 1
        deadline2 = time.time() + 120
        # wait for the application to finish storing, then read everything back
        while True:
            stored.clear(); page = 1
            while True:
                r = api.get("/api/Messages", params={"searchTerms": f"LOAD {run_id}", "pageSize": 1000, "page": page}).json()
                for m in r["results"]:
                    stored[m["subject"].replace("LOAD ", "")] += 1
                if page >= r["pageCount"]:
                    break
                page += 1
            if sum(stored.values()) >= len(acked) or time.time() > deadline2:
                break
            time.sleep(1)
        ackset = set(acked)
        result["stored"] = sum(stored.values())
        result["lost"] = len(ackset - set(stored))
        result["duplicates"] = sum(c - 1 for c in stored.values() if c > 1)
        result["unexpected"] = len(set(stored) - ackset)
    return result


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--host", default="127.0.0.1"); ap.add_argument("--port", type=int, required=True)
    ap.add_argument("--connections", type=int, default=10); ap.add_argument("--per-connection", type=int, default=20)
    ap.add_argument("--size-kb", type=int, default=2)
    a = ap.parse_args()
    print(json.dumps(run(a.host, a.port, a.connections, a.per_connection, a.size_kb, None), indent=1))
