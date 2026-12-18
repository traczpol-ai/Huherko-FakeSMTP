#!/usr/bin/env python3
"""Performance orchestrator (stage 7, section 7): starts its OWN isolated server, seeds data, runs k6 + SMTP load
phases and samples CPU / RAM / threads / sockets of the server process. Writes perf/out/perf-results.json.

  python3 perf/run_perf.py --phases normal,peak,smtp,spike,recovery --soak-minutes 0
  python3 perf/run_perf.py --phases soak --soak-minutes 60

Never run against production or a shared runner: the phases are destructive for load (they fill the mailbox).
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
import threading
import time
from pathlib import Path

import psutil
import requests

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
from harness import Api, Server, make_message, send  # noqa: E402
import smtp_load  # noqa: E402

OUT = HERE / "out"


class Monitor:
    """Samples the server process every `interval` seconds."""

    def __init__(self, server: Server, interval=2.0):
        self.server, self.interval, self.samples, self._stop = server, interval, [], False
        self.t = threading.Thread(target=self._run, daemon=True)

    def _run(self):
        proc = None
        while not self._stop:
            try:
                if proc is None or proc.pid != self.server.proc.pid:
                    proc = psutil.Process(self.server.proc.pid)
                    proc.cpu_percent(None)
                with proc.oneshot():
                    conns = len([c for c in proc.net_connections(kind="tcp") if c.status == "ESTABLISHED"])
                    self.samples.append({"t": time.time(), "cpu_pct": proc.cpu_percent(None), "rss_mb": proc.memory_info().rss / 2**20,
                                         "threads": proc.num_threads(), "fds": proc.num_fds(), "tcp_established": conns})
            except (psutil.Error, AttributeError):
                proc = None
            time.sleep(self.interval)

    def start(self):
        self.t.start(); return self

    def stop(self, since=0.0):
        self._stop = True; self.t.join(5)
        s = [x for x in self.samples if x["t"] >= since]
        if not s:
            return {}
        cpu = sorted(x["cpu_pct"] for x in s)
        return {"samples": len(s), "cpu_avg_pct": round(sum(cpu) / len(cpu), 1), "cpu_max_pct": round(cpu[-1], 1),
                "rss_start_mb": round(s[0]["rss_mb"], 1), "rss_end_mb": round(s[-1]["rss_mb"], 1), "rss_max_mb": round(max(x["rss_mb"] for x in s), 1),
                "threads_max": max(x["threads"] for x in s), "fds_max": max(x["fds"] for x in s), "tcp_established_max": max(x["tcp_established"] for x in s)}


def k6(env, name, extra=()):
    OUT.mkdir(exist_ok=True)
    summary = OUT / f"k6-{name}.json"
    e = dict(os.environ, **{k: str(v) for k, v in env.items()}, SUMMARY_OUT=str(summary))
    p = subprocess.run(["k6", "run", "--quiet", "--no-usage-report", str(HERE / "http_load.js"), *extra], env=e, capture_output=True, text=True)
    (OUT / f"k6-{name}.log").write_text(p.stdout + p.stderr)
    d = json.loads(summary.read_text())
    m = d["metrics"]
    dur = m["http_req_duration"]["values"]
    reqs = m["http_reqs"]["values"]
    return {"requests": int(reqs["count"]), "rps": round(reqs["rate"], 1),
            "http_failed_pct": round(m.get("http_req_failed", {"values": {"rate": 0}})["values"]["rate"] * 100, 3),
            "functional_fail_pct": round(m.get("functional_fail", {"values": {"rate": 0}})["values"]["rate"] * 100, 3),
            "checks_pass_pct": round(m["checks"]["values"]["rate"] * 100, 3) if "checks" in m else None,
            "ms": {"p50": round(dur["med"], 1), "p90": round(dur["p(90)"], 1), "p95": round(dur["p(95)"], 1), "p99": round(dur["p(99)"], 1), "max": round(dur["max"], 1)},
            "iterations": int(m["iterations"]["values"]["count"]), "vus_max": int(m["vus_max"]["values"]["value"])}


def seed(srv, api, n=2000):
    t0 = time.time()
    r = smtp_load.run("127.0.0.1", srv.smtp_port, 20, n // 20, 4, api, run_id="seed0001")
    for i in range(5):
        send(srv, make_message(subject=f"needle {i}", text="needle in a haystack"))
    ids = [m["id"] for m in api.messages(pageSize=200, page=1)["results"]]
    return {"seeded": r["stored"], "seconds": round(time.time() - t0, 1)}, ids


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--phases", default="normal,peak,smtp,spike,recovery")
    ap.add_argument("--soak-minutes", type=float, default=0)
    ap.add_argument("--seed", type=int, default=2000)
    ap.add_argument("--peak-levels", default="10,25,50,100")
    ap.add_argument("--smtp-levels", default="10,25,50,100")
    ap.add_argument("--phase-seconds", type=int, default=45)
    ap.add_argument("--out", default=str(OUT / "perf-results.json"))
    a = ap.parse_args()
    OUT.mkdir(exist_ok=True)
    phases = a.phases.split(",")
    srv = Server(extra_args=["--maxconnectionsperclient=0", "--maxconnections=2000"]).start()
    admin = srv.admin()
    token = admin.create_token("perf", 2)
    api = Api.bearer(srv, token)
    result = {"environment": {"cpus": psutil.cpu_count(), "ram_gb": round(psutil.virtual_memory().total / 2**30, 1), "load_generator": "same host (k6 + python)",
                              "server": "Release build, SQLite, isolated data dir"}, "phases": {}}
    mon = Monitor(srv).start()
    try:
        s, ids = seed(srv, api, a.seed)
        result["seed"] = s
        base = {"BASE_URL": srv.base, "TOKEN": token, "IDS": ",".join(ids)}

        def phase(name, fn):
            t0 = time.time()
            try:
                r = fn()
            except Exception as e:  # keep going, record INCOMPLETE
                r = {"status": "INCOMPLETE", "reason": repr(e)}
            r["resources"] = {k: v for k, v in Monitor.stop.__annotations__.items()} if False else r.get("resources", {})
            snap = [x for x in mon.samples if x["t"] >= t0]
            if snap:
                r["resources"] = {"cpu_avg_pct": round(sum(x["cpu_pct"] for x in snap) / len(snap), 1), "cpu_max_pct": round(max(x["cpu_pct"] for x in snap), 1),
                                  "rss_max_mb": round(max(x["rss_mb"] for x in snap), 1), "rss_end_mb": round(snap[-1]["rss_mb"], 1),
                                  "threads_max": max(x["threads"] for x in snap), "tcp_established_max": max(x["tcp_established"] for x in snap)}
            result["phases"][name] = r
            Path(a.out).write_text(json.dumps(result, indent=1))
            print(name, json.dumps(r)[:400], flush=True)

        secs = f"{a.phase_seconds}s"
        if "normal" in phases:
            phase("A_normal_5vu_think1s", lambda: k6({**base, "VUS": 5, "THINK": 1, "DURATION": secs}, "normal"))
        if "peak" in phases:
            for n in map(int, a.peak_levels.split(",")):
                phase(f"B_peak_{n}vu", lambda n=n: k6({**base, "VUS": n, "THINK": 0.3, "DURATION": secs}, f"peak{n}"))
        if "smtp" in phases:
            for n in map(int, a.smtp_levels.split(",")):
                phase(f"C_smtp_{n}conn", lambda n=n: smtp_load.run("127.0.0.1", srv.smtp_port, n, max(10, 600 // n), 4, api))
        if "spike" in phases:
            def spike():
                r = k6({**base, "VUS": 100, "THINK": 0.2, "PROFILE": "spike"}, "spike")
                time.sleep(2)
                t0 = time.time(); ok = requests.get(srv.base + "/api/Version", timeout=10).status_code < 500
                after = k6({**base, "VUS": 5, "THINK": 1, "DURATION": "15s"}, "after-spike")
                r["after_spike_p95_ms"] = after["ms"]["p95"]; r["after_spike_failed_pct"] = after["http_failed_pct"]; r["alive_after"] = ok
                return r
            phase("D_spike_10_to_100vu", spike)
        if "recovery" in phases:
            def recovery():
                out = {}
                done, stop = [], threading.Event()
                def sender():
                    i = 0
                    while not stop.is_set():
                        try:
                            send(srv, make_message(subject=f"REC {i:05d}"))
                            done.append(i)
                        except Exception:
                            time.sleep(0.2)
                        i += 1
                th = threading.Thread(target=sender); th.start()
                time.sleep(5)
                t0 = time.time(); srv.stop(kill=True); t_kill = time.time()
                srv.start(); out["restart_to_ready_s"] = round(time.time() - t_kill, 1)
                time.sleep(5); stop.set(); th.join(30)
                a2 = Api.login(srv, "qaadmin", "QA-Admin-Pass-2026!")
                tok = a2.create_token("perf2", 1)
                api2 = Api.bearer(srv, tok)
                have = set()
                page = 1
                while True:
                    r = api2.get("/api/Messages", params={"searchTerms": "REC ", "pageSize": 1000, "page": page}).json()
                    have |= {m["subject"] for m in r["results"]}
                    if page >= r["pageCount"]: break
                    page += 1
                missing = [i for i in done if f"REC {i:05d}" not in have]
                out.update({"acked": len(done), "stored": len(have), "acked_but_missing": len(missing), "service_resumed": True})
                return out
            phase("F_recovery_kill_restart_under_load", recovery)
        if "scale" in phases:
            def scale_phase():
                out = {}
                have = api.messages(pageSize=1)["rowCount"]
                for target in (2000, 10000, 25000):
                    if have < target:
                        smtp_load.run("127.0.0.1", srv.smtp_port, 20, (target - have) // 20, 2, None, run_id=f"scale{target}")
                        time.sleep(3)
                    have = api.messages(pageSize=1)["rowCount"]
                    r = k6({**base, "VUS": 5, "THINK": 0.2, "DURATION": "20s"}, f"scale{target}")
                    out[f"{have}_messages"] = {"rps": r["rps"], "p50_ms": r["ms"]["p50"], "p95_ms": r["ms"]["p95"], "p99_ms": r["ms"]["p99"], "failed_pct": r["http_failed_pct"]}
                    t = time.perf_counter(); api.messages(pageSize=50); out[f"{have}_messages"]["single_list_ms"] = round((time.perf_counter() - t) * 1000)
                return out
            phase("G_scale_list_vs_database_size", scale_phase)
        if a.soak_minutes > 0:
            def soak():
                tok2 = Api.login(srv, "qaadmin", "QA-Admin-Pass-2026!")
                dur = int(a.soak_minutes * 60)
                stop = threading.Event(); sent = []; errs = []
                def trickle():
                    i = 0
                    while not stop.is_set():
                        try:
                            send(srv, make_message(subject=f"SOAK {i:07d}", text="s" * 2000)); sent.append(i)
                        except Exception as e:
                            errs.append(repr(e)[:80])
                        i += 1
                        time.sleep(0.5)
                th = threading.Thread(target=trickle); th.start()
                t0 = time.time()

                def checkpoint():  # an interrupted soak (environment restart) still leaves honest partial data
                    while not stop.is_set():
                        snap_c = [x for x in mon.samples if x["t"] >= t0]
                        if snap_c:
                            cpu = [x["cpu_pct"] for x in snap_c]
                            Path(a.out + ".checkpoint.json").write_text(json.dumps({
                                "elapsed_s": round(time.time() - t0), "planned_s": dur, "smtp_sent": len(sent), "smtp_errors": len(errs),
                                "cpu_avg": round(sum(cpu) / len(cpu), 1), "rss_first_mb": round(snap_c[0]["rss_mb"], 1), "rss_last_mb": round(snap_c[-1]["rss_mb"], 1),
                                "rss_max_mb": round(max(x["rss_mb"] for x in snap_c), 1), "fds_last": snap_c[-1]["fds"], "threads_last": snap_c[-1]["threads"]}))
                        time.sleep(30)
                threading.Thread(target=checkpoint, daemon=True).start()
                r = k6({**base, "VUS": 10, "THINK": 1, "DURATION": f"{dur}s"}, "soak")
                stop.set(); th.join(30)
                time.sleep(3)
                have = set(); page = 1
                while True:
                    q = api.get("/api/Messages", params={"searchTerms": "SOAK ", "pageSize": 1000, "page": page}).json()
                    have |= {m["subject"] for m in q["results"]}
                    if page >= q["pageCount"]: break
                    page += 1
                snap = [x for x in mon.samples if x["t"] >= t0]
                n = max(1, len(snap) // 10)
                first = sum(x["rss_mb"] for x in snap[:n]) / n; last = sum(x["rss_mb"] for x in snap[-n:]) / n
                r.update({"minutes": a.soak_minutes, "smtp_sent": len(sent), "smtp_stored": len(have), "smtp_lost": len([i for i in sent if f"SOAK {i:07d}" not in have]),
                          "smtp_errors": len(errs), "rss_first_10pct_mb": round(first, 1), "rss_last_10pct_mb": round(last, 1),
                          "rss_growth_pct": round((last - first) / first * 100, 1), "fds_first": snap[0]["fds"], "fds_last": snap[-1]["fds"],
                          "threads_first": snap[0]["threads"], "threads_last": snap[-1]["threads"]})
                (OUT / "soak-samples.json").write_text(json.dumps(snap[::5]))
                return r
            phase(f"E_soak_{int(a.soak_minutes)}min", soak)
    finally:
        mon._stop = True
        result["server_log_errors"] = [l for l in srv.tail(200000).splitlines() if "[ERR]" in l or "[FTL]" in l][:20]
        Path(a.out).write_text(json.dumps(result, indent=1))
        srv.cleanup()


if __name__ == "__main__":
    main()
