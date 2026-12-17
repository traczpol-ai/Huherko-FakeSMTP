#!/usr/bin/env python3
"""SMTP memory and slow-client load test (round 5: RA-005 and RA-006 of the re-audit). Python 3 standard library only, loopback only.

Scenario A (RA-005): many concurrent connections each stream a message of the size limit (default 50 MB) so that, if messages were buffered
in memory, the server would need connections x size. Scenario B (RA-006): many connections that send one line every few seconds
(slow drip) while a legitimate client keeps trying to deliver mail.
The memory of the server is measured outside (docker stats sampler + OOMKilled flag in the workflow); this script reports the protocol-level outcome.
Exit code: 0 = ran, 2 = setup problem. The verdict is computed by tools/security/load_verdict.py.
"""
import argparse
import asyncio
import json
import sys
import time

LINE = (b"X" * 76) + b"\r\n"


async def read_reply(r, timeout=20):
    code, text = None, b""
    while True:
        line = await asyncio.wait_for(r.readline(), timeout)
        if not line:
            return code, text
        text += line
        if len(line) >= 4 and line[3:4] == b" ":
            try:
                code = int(line[:3])
            except ValueError:
                code = None
            return code, text


async def open_session(port, rcpt, source=None):
    kw = {"local_addr": (source, 0)} if source else {}
    r, w = await asyncio.wait_for(asyncio.open_connection("127.0.0.1", port, **kw), 10)
    code, _ = await read_reply(r)
    if code != 220:
        raise RuntimeError(f"greeting {code}")
    for cmd in (b"EHLO load.test\r\n", b"MAIL FROM:<load@test.local>\r\n", b"RCPT TO:<" + rcpt + b">\r\n", b"DATA\r\n"):
        w.write(cmd)
        await w.drain()
        code, _ = await read_reply(r)
        if code not in (250, 354):
            raise RuntimeError(f"{cmd[:4]!r} -> {code}")
    return r, w


async def big_sender(port, mb, idx, out):
    try:
        # spread over 10 loopback addresses (10 connections each) so the per-client limit does not hide the memory test
        r, w = await open_session(port, b"load%d@test.local" % idx, "127.0.1.%d" % (idx % 10 + 1))
    except Exception as e:  # noqa: BLE001
        out.append(("connect", repr(e)[:80]))
        return
    sent = 0
    target = mb * 1024 * 1024
    chunk = LINE * 800
    try:
        while sent < target:
            w.write(chunk)
            await asyncio.wait_for(w.drain(), 60)
            sent += len(chunk)
            # the server may answer early (552) and stop reading
            if r._buffer:  # noqa: SLF001
                break
        w.write(b".\r\n")
        await w.drain()
        code, text = await read_reply(r, 120)
        out.append((code, sent))
    except Exception as e:  # noqa: BLE001
        out.append(("error", repr(e)[:80]))
    finally:
        try:
            w.close()
        except Exception:  # noqa: BLE001
            pass


async def slow_sender(port, seconds, idx, interval, out):
    try:
        r, w = await open_session(port, b"slow%d@test.local" % idx)
    except Exception as e:  # noqa: BLE001
        out.append(("connect", repr(e)[:80]))
        return
    end = time.time() + seconds
    try:
        while time.time() < end:
            w.write(b"X-Slow: 1\r\n")
            await w.drain()
            await asyncio.sleep(interval)
        out.append(("held", int(seconds)))
    except Exception as e:  # noqa: BLE001
        out.append(("dropped", int(seconds - (end - time.time()))))
    finally:
        try:
            w.close()
        except Exception:  # noqa: BLE001
            pass


async def legit_delivery(port, tag, source="127.0.0.2"):
    """A legitimate client from ANOTHER address (127.0.0.2): the attacker holds connections from 127.0.0.1."""
    t0 = time.time()
    try:
        r, w = await open_session(port, b"legit@test.local", source)
        w.write(b"Subject: legit " + tag.encode() + b"\r\n\r\nhello\r\n.\r\n")
        await w.drain()
        code, _ = await read_reply(r, 20)
        w.write(b"QUIT\r\n")
        w.close()
        return code == 250, round(time.time() - t0, 1)
    except Exception as e:  # noqa: BLE001
        return False, repr(e)[:80]


async def alive(port):
    try:
        r, w = await asyncio.wait_for(asyncio.open_connection("127.0.0.1", port), 10)
        code, _ = await read_reply(r, 10)
        w.close()
        return code == 220
    except Exception:  # noqa: BLE001
        return False


async def main_async(a):
    result = {"smtp_port": a.smtp_port, "scenario": a.scenario}
    result["alive_before"] = await alive(a.smtp_port)
    if a.scenario == "slow":
        return await slow_scenario(a, result)

    # Scenario A: concurrent big messages
    out = []
    t0 = time.time()
    await asyncio.wait_for(asyncio.gather(*[big_sender(a.smtp_port, a.size_mb, i, out) for i in range(a.connections)]), a.timeout)
    codes = {}
    for c, _ in out:
        codes[str(c)] = codes.get(str(c), 0) + 1
    result["big"] = {"connections": a.connections, "size_mb": a.size_mb, "seconds": round(time.time() - t0, 1), "outcomes": codes}
    await asyncio.sleep(3)
    result["alive_after_big"] = await alive(a.smtp_port)
    ok, info = await legit_delivery(a.smtp_port, "after-big")
    result["legit_after_big"] = {"ok": ok, "info": info}
    return result


async def slow_scenario(a, result):
    # Scenario B: slow drip
    out = []
    slow = [asyncio.create_task(slow_sender(a.smtp_port, a.slow_seconds, i, 5, out)) for i in range(a.slow_connections)]
    await asyncio.sleep(min(20, a.slow_seconds / 3))
    ok_mid, info_mid = await legit_delivery(a.smtp_port, "during-slow")
    await asyncio.gather(*slow)
    codes = {}
    for c, _ in out:
        codes[str(c)] = codes.get(str(c), 0) + 1
    result["slow"] = {"connections": a.slow_connections, "seconds": a.slow_seconds, "outcomes": codes,
                      "legit_during": {"ok": ok_mid, "info": info_mid}}
    await asyncio.sleep(2)
    result["alive_after_slow"] = await alive(a.smtp_port)
    ok2, info2 = await legit_delivery(a.smtp_port, "after-slow")
    result["legit_after_slow"] = {"ok": ok2, "info": info2}
    return result


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--smtp-port", type=int, required=True)
    ap.add_argument("--scenario", choices=("big", "slow"), required=True)
    ap.add_argument("--connections", type=int, default=100)
    ap.add_argument("--size-mb", type=int, default=50)
    ap.add_argument("--slow-connections", type=int, default=150)
    ap.add_argument("--slow-seconds", type=int, default=90)
    ap.add_argument("--timeout", type=int, default=600)
    ap.add_argument("--out", required=True)
    a = ap.parse_args()
    try:
        res = asyncio.run(main_async(a))
    except Exception as e:  # noqa: BLE001
        res = {"error": repr(e)}
        json.dump(res, open(a.out, "w"), indent=2)
        print("ERROR", repr(e), file=sys.stderr)
        return 2
    json.dump(res, open(a.out, "w"), indent=2)
    print(json.dumps(res, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
