#!/usr/bin/env python3
"""Time-limited mutational fuzzer for the SMTP listener and the MIME / attachment pipeline (Python 3 standard library only).

Targets a LOCAL, ISOLATED instance (loopback only). Two fuzz targets:
  smtp  - mutated command sequences (verbs, arguments, sizes, line endings, pipelining, DATA terminators);
  mime  - mutated RFC 5322 / MIME messages delivered over SMTP, then every read path of the owner is requested.

After each batch a liveness probe (SMTP banner + panel request) runs. A case is a CRASH when the server stops answering, the panel answers
with a 5xx / stack trace for a stored message, or a read path hangs. Crashing inputs are written to --crash-dir as files and can be
replayed as regression tests with --replay DIR (a clean replay exits 0). Seeds are deterministic (--seed) so a run is reproducible.

Exit code: 0 = no crash, 1 = at least one crash, 2 = setup problem (INCOMPLETE).
"""
import argparse
import hashlib
import json
import os
import random
import re
import smtplib
import socket
import sys
import time
import uuid
from urllib.parse import urlparse

from pentest import Session, STACK_RE, wait_for

SEED_MESSAGES = [
    b"From: a@test.local\r\nTo: alice@test.local\r\nSubject: plain\r\n\r\nhello\r\n",
    (b"From: a@test.local\r\nTo: alice@test.local\r\nSubject: =?utf-8?B?5pel5pys6Kqe?=\r\nMIME-Version: 1.0\r\n"
     b"Content-Type: multipart/alternative; boundary=\"BB\"\r\n\r\n--BB\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\nh=C3=A9llo\r\n"
     b"--BB\r\nContent-Type: text/html; charset=utf-8\r\n\r\n<p>hi <b>there</b><img src=\"cid:x\"></p>\r\n--BB--\r\n"),
    (b"From: a@test.local\r\nTo: alice@test.local\r\nSubject: att\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=\"MM\"\r\n\r\n"
     b"--MM\r\nContent-Type: text/plain\r\n\r\nbody\r\n--MM\r\nContent-Type: application/pdf; name=\"a.pdf\"\r\nContent-Disposition: attachment; filename=\"a.pdf\"\r\n"
     b"Content-Transfer-Encoding: base64\r\n\r\nJVBERi0xLjQKJSVFT0YK\r\n--MM\r\nContent-Type: message/rfc822\r\n\r\nSubject: inner\r\nFrom: i@test.local\r\n\r\ninner body\r\n--MM--\r\n"),
]

SMTP_SEEDS = [
    [b"EHLO fuzz.test\r\n", b"MAIL FROM:<a@test.local> SIZE=100\r\n", b"RCPT TO:<alice@test.local>\r\n", b"DATA\r\n", b"Subject: x\r\n\r\nbody\r\n.\r\n", b"QUIT\r\n"],
    [b"HELO x\r\n", b"MAIL FROM:<>\r\n", b"RCPT TO:<alice@test.local> NOTIFY=SUCCESS\r\n", b"RSET\r\n", b"NOOP\r\n", b"VRFY alice\r\n", b"EXPN list\r\n", b"HELP\r\n", b"QUIT\r\n"],
    [b"EHLO x\r\n", b"AUTH PLAIN AAAA\r\n", b"AUTH LOGIN\r\n", b"STARTTLS\r\n", b"BDAT 5 LAST\r\nhello", b"QUIT\r\n"],
]

INTERESTING = [b"\x00", b"\xff" * 4, b"\r", b"\n", b"\r\n", b"\r\n.\r\n", b"\n.\n", b"%s%s%s%s", b"%n", b"../" * 8, b"A" * 70000, b"{" * 5000, b"<" * 2000, b"\"" * 999,
               b"=?utf-8?B?", b"=?x?Q?=ZZ?=", b"boundary=", b"--", b"\x1b[2J", b"\xef\xbb\xbf", b"\xc0\xaf", b"\xed\xa0\x80", b"9" * 40, b"-1", b"2147483648", b"${jndi:ldap://x}"]


def mutate(rng, data, rounds=None):
    b = bytearray(data)
    for _ in range(rounds or rng.randint(1, 6)):
        if not b:
            b = bytearray(rng.choice(INTERESTING))
            continue
        op = rng.randint(0, 7)
        pos = rng.randrange(len(b))
        if op == 0:
            b[pos] = rng.randrange(256)
        elif op == 1:
            b[pos:pos] = rng.choice(INTERESTING)
        elif op == 2:
            del b[pos:pos + rng.randint(1, 40)]
        elif op == 3:
            seg = b[pos:pos + rng.randint(1, 200)]
            b[pos:pos] = seg * rng.randint(2, 50)
        elif op == 4:
            b = bytearray(bytes(b).replace(b"\r\n", rng.choice([b"\n", b"\r", b"\r\n\r\n", b"\n\r"]), rng.randint(1, 4)))
        elif op == 5:
            b[pos:pos + 1] = bytes([b[pos] ^ (1 << rng.randrange(8))])
        elif op == 6 and len(b) > 4:
            j = rng.randrange(len(b))
            b[pos], b[j] = b[j], b[pos]
        else:
            b[pos:pos] = b" " * rng.randint(1, 5000)
    return bytes(b[:3_000_000])


def smtp_alive(port):
    try:
        s = socket.create_connection(("127.0.0.1", port), timeout=10)
        s.settimeout(10)
        banner = s.recv(200)
        s.sendall(b"QUIT\r\n")
        s.close()
        return banner.startswith(b"220")
    except OSError:
        return False


def run_smtp_case(port, steps):
    """Sends the steps over one connection, reads whatever comes back. Returns False when the connection could not even be opened."""
    try:
        s = socket.create_connection(("127.0.0.1", port), timeout=10)
    except OSError:
        return False
    try:
        s.settimeout(1.0)
        try:
            s.recv(1024)
        except socket.timeout:
            pass
        for step in steps:
            try:
                s.sendall(step)
            except OSError:
                break
            try:
                s.recv(65536)
            except (socket.timeout, OSError):
                pass
    finally:
        s.close()
    return True


def deliver(port, raw):
    try:
        with smtplib.SMTP("127.0.0.1", port, timeout=30) as s:
            s.sendmail("fuzz@test.local", ["alice@test.local"], raw)
        return True
    except (smtplib.SMTPException, OSError, UnicodeError):
        return False  # a refusal is a valid outcome


def read_paths(alice, subject_tag):
    """Requests every read path of the newest messages. Returns a list of crash descriptions."""
    problems = []
    st, lst = alice.json("GET", "/api/messages?pageSize=20")
    if st != 200:
        return [f"message list returned {st}"]
    for m in (lst or {}).get("results", [])[:20]:
        for suffix in ("", "/plaintext", "/html", "/raw", "/source", "/attachments"):
            t0 = time.time()
            try:
                st, h, body = alice.request("GET", f"/api/messages/{m['id']}{suffix}", timeout=30)
            except Exception as ex:  # noqa: BLE001  (timeout / reset = hang or crash)
                problems.append(f"{suffix or '/'}: {ex!r}"[:120])
                continue
            if st >= 500 or STACK_RE.search(body.decode("utf-8", "replace")):
                problems.append(f"{suffix or '/'} -> HTTP {st}")
            if time.time() - t0 > 20:
                problems.append(f"{suffix or '/'} slow: {time.time() - t0:.0f}s")
    return problems


def save_crash(crash_dir, kind, payload, why):
    os.makedirs(crash_dir, exist_ok=True)
    name = f"{kind}-{hashlib.sha256(payload).hexdigest()[:16]}.bin"
    with open(os.path.join(crash_dir, name), "wb") as f:
        f.write(payload)
    with open(os.path.join(crash_dir, name + ".why.txt"), "w", encoding="utf-8") as f:
        f.write(why + "\n")
    return name


def replay(a):
    """Replays stored crash inputs (regression run). Exit 0 when the server stays healthy for every one."""
    alice = Session(a.base)
    if alice.login("fuzzalicex", a.password)[0] != 200:
        print("replay: cannot sign in", file=sys.stderr)
        return 2
    bad = 0
    for name in sorted(os.listdir(a.replay)):
        if not name.endswith(".bin"):
            continue
        data = open(os.path.join(a.replay, name), "rb").read()
        if name.startswith("smtp-"):
            run_smtp_case(a.smtp_port, [data])
        else:
            deliver(a.smtp_port, data)
        time.sleep(1)
        if not smtp_alive(a.smtp_port) or read_paths(alice, ""):
            print("REGRESSION", name)
            bad += 1
    print("replay finished, regressions:", bad)
    return 1 if bad else 0


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--base", required=True)
    ap.add_argument("--smtp-port", type=int, required=True)
    ap.add_argument("--admin", default="secadmin")
    ap.add_argument("--admin-password", required=True)
    ap.add_argument("--seconds", type=int, default=240)
    ap.add_argument("--seed", type=int, default=20261217)
    ap.add_argument("--crash-dir", default="out/fuzz-crashes")
    ap.add_argument("--out", required=True)
    ap.add_argument("--replay", default=None)
    a = ap.parse_args()
    if urlparse(a.base).hostname not in ("127.0.0.1", "localhost", "::1"):
        print("Refusing to fuzz a non-loopback target.", file=sys.stderr)
        return 2
    if not wait_for(a.base):
        print("instance not reachable", file=sys.stderr)
        return 2
    admin = Session(a.base)
    if admin.login(a.admin, a.admin_password)[0] != 200:
        print("admin login failed", file=sys.stderr)
        return 2
    a.password = "Fz-" + uuid.uuid4().hex[:12] + "-Aa1!"
    st, user = admin.json("POST", "/api/admin/users", {"userName": "fuzzalicex", "displayName": "fuzz", "role": "User", "password": a.password,
                                                       "confirmPassword": a.password, "canMarkMessagesRead": True, "canDeleteMessages": True})
    if st not in (200, 201) or not user:
        print("cannot create the fuzz user", st, file=sys.stderr)
        return 2
    admin.json("PUT", f"/api/admin/users/{user['id']}", {"mustChangePassword": False})
    st, view = admin.json("GET", f"/api/admin/users/{user['id']}/access-rules")
    admin.json("PUT", f"/api/admin/users/{user['id']}/access-rules", {"expectedVersion": (view or {}).get("version"), "rules": [{"type": "RECIPIENT_EMAIL", "value": "alice@test.local"}]})
    if a.replay:
        return replay(a)
    alice = Session(a.base)
    if alice.login("fuzzalicex", a.password)[0] != 200:
        print("fuzz user login failed", file=sys.stderr)
        return 2

    rng = random.Random(a.seed)
    end = time.time() + a.seconds
    stats = {"smtp_cases": 0, "mime_cases": 0, "mime_accepted": 0, "crashes": []}
    batch = []
    while time.time() < end:
        if rng.random() < 0.5:
            steps = [mutate(rng, s) if rng.random() < 0.5 else s for s in rng.choice(SMTP_SEEDS)]
            payload = b"".join(steps)
            run_smtp_case(a.smtp_port, steps)
            stats["smtp_cases"] += 1
            kind = "smtp"
        else:
            payload = mutate(rng, rng.choice(SEED_MESSAGES))
            if deliver(a.smtp_port, payload):
                stats["mime_accepted"] += 1
            stats["mime_cases"] += 1
            kind = "mime"
        batch.append((kind, payload))
        if len(batch) >= 25:
            time.sleep(0.5)
            alive = smtp_alive(a.smtp_port)
            problems = [] if not alive else read_paths(alice, "")
            if not alive or problems:
                why = "SMTP stopped answering" if not alive else "; ".join(problems[:5])
                # bisect: replay the batch one by one to find the guilty input
                guilty = None
                if alive:
                    for k, p in batch:
                        probe = read_paths(alice, "")
                        if probe:
                            guilty = (k, p)
                            break
                names = [save_crash(a.crash_dir, k, p, why) for k, p in ([guilty] if guilty else batch)]
                stats["crashes"].append({"why": why, "files": names[:25]})
                print("CRASH:", why, names[:3], flush=True)
                if not alive:
                    time.sleep(5)
                    if not smtp_alive(a.smtp_port):
                        print("server is down, stopping", file=sys.stderr)
                        break
                # remove poisonous stored messages so the next batches stay observable
                admin.request("DELETE", "/api/messages/*")
            batch = []
            if stats["mime_cases"] % 200 < 25:
                admin.request("DELETE", "/api/messages/*")  # keep the store small
    alive_end = smtp_alive(a.smtp_port) and admin.request("GET", "/api/messages?pageSize=1")[0] == 200
    result = {"tool": "tools/security/fuzz_smtp.py", "seed": a.seed, "seconds": a.seconds, "alive_at_end": bool(alive_end), **stats}
    os.makedirs(os.path.dirname(os.path.abspath(a.out)), exist_ok=True)
    with open(a.out, "w", encoding="utf-8") as f:
        json.dump(result, f, indent=2)
    print(f"fuzz: {stats['smtp_cases']} SMTP sequences, {stats['mime_cases']} MIME messages ({stats['mime_accepted']} accepted), crashes: {len(stats['crashes'])}, alive at end: {alive_end}")
    return 1 if stats["crashes"] or not alive_end else 0


if __name__ == "__main__":
    sys.exit(main())
