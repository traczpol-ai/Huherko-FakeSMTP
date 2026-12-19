"""Chaos test (stage 10, section 3: fault injection and chaos): random faults while mail keeps arriving.

For QA_CHAOS_SECONDS (default 45; the weekly workflow uses 600) a set of SMTP senders delivers uniquely numbered messages
while a chaos loop injects, at random intervals, one of
    kill -9 + restart        (crash)
    SIGSTOP 2-5 s, SIGCONT   (frozen process: stalled disk or CPU starvation)
    idle connection flood    (100 sockets that say nothing)
    garbage on the SMTP port (binary noise, over-long lines)
    API hammering with invalid requests
The seed is printed so a failure can be repeated (QA_CHAOS_SEED).

Pass criteria (invariants, not timing):
  1. every message the server ACKNOWLEDGED (250) is stored after the last recovery (none lost),
  2. no message is stored twice (senders never resend an acknowledged id),
  3. the SQLite file passes integrity_check and foreign_key_check,
  4. /api/health answers ok within 60 s after the last fault (recovery time is recorded in the result detail).
"""
import os
import random
import signal
import smtplib
import socket
import sqlite3
import threading
import time
from collections import Counter

import pytest
import requests

from harness import Server, make_message

pytestmark = pytest.mark.layer("chaos")

DURATION = int(os.environ.get("QA_CHAOS_SECONDS", "45"))


def sender(server, ident, stop, acked, attempts):
    n = 0
    while not stop.is_set():
        n += 1
        subject = f"chaos-{ident}-{n}"
        attempts.append(subject)
        try:
            with smtplib.SMTP("127.0.0.1", server.smtp_port, timeout=6) as c:
                c.send_message(make_message(subject=subject, text="x" * 2000))
            acked.append(subject)
        except Exception:        # noqa: BLE001  connection refused, reset, timeout: not acknowledged
            time.sleep(0.2)


def flood(port, count=100, hold=3.0):
    socks = []
    for _ in range(count):
        try:
            socks.append(socket.create_connection(("127.0.0.1", port), timeout=2))
        except OSError:
            break
    time.sleep(hold)
    for s in socks:
        try:
            s.close()
        except OSError:
            pass


def garbage(port, rnd):
    try:
        with socket.create_connection(("127.0.0.1", port), timeout=3) as s:
            s.sendall(bytes(rnd.getrandbits(8) for _ in range(2000)) + b"\r\n" + b"A" * 70000 + b"\r\n")
            s.settimeout(1)
            try:
                s.recv(200)
            except OSError:
                pass
    except OSError:
        pass


@pytest.mark.covers("TEST.chaos")
def test_random_faults_never_lose_or_duplicate_an_acknowledged_message():
    seed = int(os.environ.get("QA_CHAOS_SEED", str(int(time.time()))))
    rnd = random.Random(seed)
    s = Server(env={"SERVEROPTIONS__APIRATELIMITPERMINUTE": "0", "SERVEROPTIONS__APIANONYMOUSRATELIMITPERMINUTE": "0",
                    "SERVEROPTIONS__MAXCONNECTIONSPERCLIENT": "0"}).start()
    try:
        admin = s.admin()
        stop, acked, attempts = threading.Event(), [], []
        threads = [threading.Thread(target=sender, args=(s, i, stop, acked, attempts), daemon=True) for i in range(4)]
        for t in threads:
            t.start()
        events = []
        t_end = time.time() + DURATION
        last_fault = time.time()
        while time.time() < t_end:
            time.sleep(rnd.uniform(2, 6))
            kind = rnd.choice(["kill", "stop", "flood", "garbage", "badapi"])
            events.append(kind)
            last_fault = time.time()
            if kind == "kill":
                s.restart(kill=True)
            elif kind == "stop" and s.proc and s.proc.poll() is None:
                os.kill(s.pid, signal.SIGSTOP); time.sleep(rnd.uniform(2, 5)); os.kill(s.pid, signal.SIGCONT)
            elif kind == "flood":
                flood(s.smtp_port)
            elif kind == "garbage":
                garbage(s.smtp_port, rnd)
            else:
                for _ in range(50):
                    try:
                        requests.post(s.base + "/api/Messages/send", data=b"{" * 100, headers={"Content-Type": "application/json"}, timeout=3)
                    except requests.RequestException:
                        pass
        stop.set()
        for t in threads:
            t.join(timeout=30)
        # recovery: the process must be up (restart if the last fault left it dead) and healthy
        if s.proc is None or s.proc.poll() is not None:
            s.start()
        t0 = time.time()
        healthy = False
        while time.time() - t0 < 60:
            try:
                if requests.get(s.base + "/api/health", timeout=3).json().get("status") == "ok":
                    healthy = True
                    break
            except (requests.RequestException, ValueError):
                pass
            time.sleep(0.5)
        recovery = round(time.time() - last_fault, 1)
        assert healthy, f"not healthy 60 s after the last fault (seed {seed}, faults {Counter(events)})"
        admin = s.admin()
        deadline = time.time() + 60
        stored = Counter()
        while time.time() < deadline:
            stored = Counter()
            page = 1
            while True:
                r = admin.get("/api/Messages", params={"pageSize": 100, "page": page, "searchTerms": "chaos-"}).json()
                stored.update(m["subject"] for m in r["results"])
                if page * 100 >= r["rowCount"]:
                    break
                page += 1
            if all(a in stored for a in acked):
                break
            time.sleep(1)
        lost = [a for a in acked if a not in stored]
        dup = [k for k, v in stored.items() if v > 1]
        s.stop()
        db = next((s.dir / "data").rglob("qa.db"))
        con = sqlite3.connect(db)
        integrity = con.execute("PRAGMA integrity_check").fetchone()[0]
        fk = con.execute("PRAGMA foreign_key_check").fetchall()
        con.close()
        print(f"chaos seed={seed} faults={dict(Counter(events))} attempts={len(attempts)} acked={len(acked)} stored={sum(stored.values())} "
              f"lost={len(lost)} duplicates={len(dup)} recovery_s={recovery}")
        assert acked, f"nothing was acknowledged at all (seed {seed})"
        assert not lost, f"{len(lost)} acknowledged messages lost, e.g. {lost[:5]} (seed {seed}, faults {Counter(events)})"
        assert not dup, f"stored twice: {dup[:5]} (seed {seed})"
        assert integrity == "ok" and not fk, (integrity, fk[:3])
    finally:
        s.cleanup()
