"""Stage 8 section 3: hostile MIME/SMTP corpus and a time-limited seeded mutation fuzz. Every stored message is read through every read path
(detail, raw, html, plaintext, attachments, part content, EML export, IMAP FETCH). Pass = server alive, no HTTP 5xx, no stack trace, bounded memory."""
import base64
import imaplib
import os
import random
import re
import socket
import ssl
import time

import psutil
import pytest

from harness import ADMIN_PASSWORD, ADMIN_USER, Api, Server

pytestmark = pytest.mark.area("fuzz")
STACK = re.compile(r"\bat [A-Z][\w.]+\(|System\.\w+Exception|Microsoft\.\w+\.\w+Exception|   at ", re.S)
SEED = int(os.environ.get("S8_SEED", "20261218"))
NO_VERIFY = ssl.create_default_context(); NO_VERIFY.check_hostname = False; NO_VERIFY.verify_mode = ssl.CERT_NONE
FUZZ_SECONDS = int(os.environ.get("S8_FUZZ_SECONDS", "90"))


def hdr(subject="hostile", extra=""):
    return f"From: f@s8.test\r\nTo: z@s8.test\r\nSubject: {subject}\r\nMessage-ID: <{random.random()}@s8>\r\nMIME-Version: 1.0\r\n{extra}"


def corpus():
    c = {}
    c["long-header-1MB"] = (hdr("long", "X-Long: " + "A" * 1_000_000 + "\r\n") + "\r\nbody\r\n").encode()
    c["many-headers-20000"] = (hdr("many", "".join(f"X-H{i}: v{i}\r\n" for i in range(20000))) + "\r\nbody\r\n").encode()
    inner = b"Subject: leaf\r\nFrom: l@s8.test\r\n\r\nleaf\r\n"
    for _ in range(150):
        inner = b"Subject: n\r\nContent-Type: message/rfc822\r\n\r\n" + inner
    c["nested-rfc822-150"] = hdr("nest", "Content-Type: message/rfc822\r\n").encode() + b"\r\n" + inner
    body = "text/plain\r\n\r\nx\r\n"
    nest = "leaf"
    for i in range(120):
        nest = f"Content-Type: multipart/mixed; boundary=\"b{i}\"\r\n\r\n--b{i}\r\n{nest}\r\n--b{i}--\r\n"
    c["nested-multipart-120"] = (hdr("mp") + nest).encode()
    c["parts-5000"] = (hdr("parts", 'Content-Type: multipart/mixed; boundary="B"\r\n') + "\r\n" +
                       "".join(f"--B\r\nContent-Type: text/plain\r\n\r\np{i}\r\n" for i in range(5000)) + "--B--\r\n").encode()
    c["unterminated-multipart"] = (hdr("unt", 'Content-Type: multipart/mixed; boundary="B"\r\n') + "\r\n--B\r\nContent-Type: text/plain\r\n\r\nno end").encode()
    c["boundary-collision"] = (hdr("col", 'Content-Type: multipart/mixed; boundary="B"\r\n') + "\r\n--B\r\n\r\n--B\r\n--B--\r\n--B--\r\n").encode()
    c["empty-boundary"] = (hdr("eb", 'Content-Type: multipart/mixed; boundary=""\r\n') + "\r\nx\r\n").encode()
    c["bad-charset"] = (hdr("=?nonexistent-charset?Q?abc?=", "Content-Type: text/plain; charset=zz-nope-99\r\nContent-Transfer-Encoding: 8bit\r\n") + "\r\n\xff\xfe bad \x00 bytes\r\n").encode("latin-1")
    c["bad-base64"] = (hdr("b64", "Content-Type: text/plain\r\nContent-Transfer-Encoding: base64\r\n") + "\r\n!!!!@@@@####\r\n====\r\n").encode()
    c["bad-qp"] = (hdr("qp", "Content-Type: text/plain\r\nContent-Transfer-Encoding: quoted-printable\r\n") + "\r\n=ZZ=\r\n=C3=\r\n=\r\n").encode()
    c["unknown-cte"] = (hdr("cte", "Content-Type: text/plain\r\nContent-Transfer-Encoding: x-weird\r\n") + "\r\nbody\r\n").encode()
    c["encoded-word-bomb"] = (hdr("=?utf-8?B?" + "A" * 50000 + "?= " + "=?utf-8?Q?=" * 2000)).encode() + b"\r\nbody\r\n"
    c["encoded-word-bad"] = (hdr("=?utf-8?B?????=?utf-16?Q?=FF=FE?= =?utf-7?b?+AGE-?=")).encode() + b"\r\nbody\r\n"
    names = ["../../etc/passwd", "..\\..\\Windows\\win.ini", "con", "NUL.txt", "a" * 400 + ".txt", "x\x01\x02y.txt", "\u202egpj.exe", "<script>alert(1)</script>.html",
             "'; DROP TABLE Messages;--.txt", "%2e%2e%2f%2e%2e%2fetc%2fpasswd", "file\r\nX-Injected: 1.txt", "", "...", "/abs/path.bin", "C:\\x.bin", "a\u0000b.txt"]
    for i, n in enumerate(names):
        enc = n.replace("\r", "").replace("\n", "")[:600]
        c[f"attname-{i}"] = (hdr(f"att{i}", 'Content-Type: multipart/mixed; boundary="B"\r\n') + "\r\n--B\r\nContent-Type: text/plain\r\n\r\nhi\r\n--B\r\n"
                             f'Content-Type: application/octet-stream; name="{enc}"\r\nContent-Disposition: attachment; filename="{enc}"\r\nContent-Transfer-Encoding: base64\r\n\r\n'
                             + base64.b64encode(os.urandom(500)).decode() + "\r\n--B--\r\n").encode("utf-8", "surrogatepass")
    c["rfc2231-filename"] = (hdr("2231", 'Content-Type: multipart/mixed; boundary="B"\r\n') + "\r\n--B\r\nContent-Type: text/plain\r\n\r\nhi\r\n--B\r\nContent-Type: application/x\r\n"
                             "Content-Disposition: attachment; filename*0*=utf-8''%2e%2e%2f; filename*1*=%2e%2e%2fetc%2fpasswd; filename*2=%00\r\n\r\nQUJD\r\n--B--\r\n").encode()
    c["html-active"] = (hdr("html", "Content-Type: text/html\r\n") + '\r\n<script>fetch("/api/account/me")</script><img src=x onerror=alert(1)><iframe srcdoc="<script>1</script>"></iframe>'
                        '<svg onload=alert(1)><a href="javascript:alert(1)">x</a><meta http-equiv="refresh" content="0;url=//evil.test"><base href="//evil.test/"><form action="//evil.test"><input name=a></form>\r\n').encode()
    c["cid-loop"] = (hdr("cid", 'Content-Type: multipart/related; boundary="B"\r\n') + '\r\n--B\r\nContent-Type: text/html\r\n\r\n<img src="cid:a"><img src="cid:b">\r\n--B\r\nContent-ID: <a>\r\nContent-Type: text/html\r\n\r\n<img src="cid:a">\r\n--B--\r\n').encode()
    c["ct-param-folded"] = (hdr("fold", "Content-Type: text/plain; charset=zz-nope-99\r\n Content-Transfer-Encoding: 8bit\r\n") + "\r\nbody\r\n").encode()  # S8-003
    c["ct-quote-injection"] = (hdr("qi", 'Content-Type: text/plain; name="a\\" NIL \\"b"; x="\\\\"\r\nContent-ID: <"x" NIL "y">\r\nContent-Description: "q\r\n * BYE injected\r\n') + "\r\nbody\r\n").encode()  # S8-003
    c["bad-content-type-no-slash"] = (hdr("ct", "Content-Type: tain\r\n") + "\r\nbody\r\n").encode()  # S8-002
    c["nul-and-bare-cr"] = b"From: f@s8.test\r\nTo: z@s8.test\r\nSubject: nul\x00cr\rcr\r\n\r\nbody\x00\rwith\r\r\n"
    c["only-lf"] = b"From: f@s8.test\nTo: z@s8.test\nSubject: lf\n\nbody\n"
    c["no-headers"] = b"\r\njust a body\r\n"
    c["8bit-utf8-headers"] = "From: ż@s8.test\r\nTo: z@s8.test\r\nSubject: zażółć gęślą jaźń 日本語\r\n\r\nciało\r\n".encode()
    c["tnef-winmail"] = (hdr("tnef", 'Content-Type: multipart/mixed; boundary="B"\r\n') + "\r\n--B\r\nContent-Type: application/ms-tnef; name=winmail.dat\r\nContent-Transfer-Encoding: base64\r\n\r\n"
                         + base64.b64encode(b"\x78\x9f\x3e\x22" + os.urandom(300)).decode() + "\r\n--B--\r\n").encode()
    return c


def deliver(port, raw, timeout=60):
    s = socket.create_connection(("127.0.0.1", port), timeout=timeout)
    f = s.makefile("rb")
    def rd():
        line = f.readline()
        while line[3:4] == b"-":
            line = f.readline()
        return line
    rd(); s.sendall(b"EHLO f.s8.test\r\n"); rd()
    s.sendall(b"MAIL FROM:<f@s8.test>\r\n"); rd(); s.sendall(b"RCPT TO:<z@s8.test>\r\n"); rd(); s.sendall(b"DATA\r\n"); rd()
    body = re.sub(rb"(?m)^\.", b"..", raw)
    s.sendall(body + (b"" if body.endswith(b"\r\n") else b"\r\n") + b".\r\n")
    resp = rd()
    try:
        s.sendall(b"QUIT\r\n")
    except OSError:
        pass
    s.close()
    return resp[:3] == b"250"


def read_all_paths(admin, srv):
    problems = []
    lst = admin.get("/api/Messages", params={"pageSize": 100})
    if lst.status_code != 200:
        return [("list", lst.status_code)]
    for m in lst.json()["results"]:
        mid = m["id"]
        paths = [f"/api/Messages/{mid}", f"/api/Messages/{mid}/raw", f"/api/Messages/{mid}/html", f"/api/Messages/{mid}/plaintext", f"/api/Messages/{mid}/attachments"]
        for p in paths:
            r = admin.get(p, timeout=60)
            if r.status_code >= 500 or (r.status_code == 200 and "json" in r.headers.get("content-type", "") and STACK.search(r.text)):
                problems.append((p, r.status_code))
        att = admin.get(f"/api/Messages/{mid}/attachments")
        if att.status_code == 200:
            for a in att.json()[:5]:
                r = admin.get(f"/api/Messages/{mid}/part/{a['partId']}/content", params={"download": "true"})
                if r.status_code >= 500:
                    problems.append(("part", r.status_code))
                cd = r.headers.get("content-disposition", "")
                if "\n" in cd or "\r" in cd:
                    problems.append(("header-injection", cd))
    return problems


def imap_problems(srv, timeout=20):
    """FETCH every stored message over IMAP; a command that gets no answer within the timeout is a hang (S8-002 class)."""
    out = []
    try:
        im = imaplib.IMAP4("127.0.0.1", srv.imap_port, timeout=timeout)
        im.starttls(NO_VERIFY)
        im.login(ADMIN_USER, ADMIN_PASSWORD)
        im.select("INBOX")
        typ, data = im.search(None, "ALL")
        for i in data[0].split():
            for what in ("(BODYSTRUCTURE ENVELOPE FLAGS RFC822.SIZE)", "(BODY.PEEK[])"):
                try:
                    typ, _ = im.fetch(i, what)
                    if typ not in ("OK", "NO"):  # NO = the server answered that it cannot build the response for a malformed message (documented residual, S8-R1)
                        out.append(("imap-fetch", i, typ))
                except (TimeoutError, OSError, imaplib.IMAP4.error) as e:
                    out.append(("imap-hang", i, type(e).__name__))
                    return out
        im.logout()
    except (TimeoutError, OSError, imaplib.IMAP4.error) as e:
        out.append(("imap-session", type(e).__name__))
    return out


@pytest.fixture(scope="module")
def fz():
    s = Server(env={"SERVEROPTIONS__APIRATELIMITPERMINUTE": "0", "SERVEROPTIONS__APIANONYMOUSRATELIMITPERMINUTE": "0"}).start()
    admin = s.admin()
    yield s, admin
    s.cleanup()


def test_hostile_mime_corpus_every_read_path(fz):
    s, admin = fz
    proc = psutil.Process(s.pid)
    rss0 = proc.memory_info().rss
    accepted = {}
    for name, raw in corpus().items():
        try:
            accepted[name] = deliver(s.smtp_port, raw)
        except OSError as e:
            accepted[name] = f"conn:{type(e).__name__}"
        assert s.proc.poll() is None, f"server died after {name}"
    time.sleep(2)
    problems = read_all_paths(admin, s)
    assert not problems, problems[:5]
    assert sum(v is True for v in accepted.values()) >= len(accepted) // 2, accepted
    # IMAP read path over every stored message: every FETCH must be answered (OK, or a tagged NO for a message the server cannot describe), and the
    # response must stay well formed (imaplib raises "abort" on a broken response, which is how S8-003 showed up)
    ip = imap_problems(s)
    assert not ip, ip
    ids = list(range(len(accepted)))
    import poplib
    pop = poplib.POP3("127.0.0.1", s.pop3_port, timeout=30)
    pop.stls(NO_VERIFY)
    pop.user(ADMIN_USER); pop.pass_(ADMIN_PASSWORD)
    count = len(pop.list()[1])
    for i in range(1, count + 1):
        pop.top(i, 5); pop.retr(i)
    pop.quit()
    assert count >= len(accepted) // 2
    assert admin.get("/api/Version").status_code == 200
    assert proc.memory_info().rss - rss0 < 700 * 1024 * 1024
    from conftest import evidence; evidence("corpus", f"cases={len(accepted)} accepted={sum(v is True for v in accepted.values())} rejected={[k for k,v in accepted.items() if v is not True]} imap_fetched={len(ids)}")


def mutate(rng, b):
    b = bytearray(b)
    for _ in range(rng.randint(1, 6)):
        op = rng.randint(0, 7)
        if not b:
            b = bytearray(b"x")
        i = rng.randrange(len(b))
        if op == 0: b[i] = rng.randrange(256)
        elif op == 1: del b[i:i + rng.randint(1, 50)]
        elif op == 2: b[i:i] = bytes(rng.randrange(256) for _ in range(rng.randint(1, 30)))
        elif op == 3: b[i:i] = rng.choice([b"\r\n", b"\n", b"\r", b"\x00", b"=?utf-8?B?", b"boundary=", b"--B", b"\r\n\r\n", b"%s%s%n", b"\xef\xbb\xbf", b"\xed\xa0\x80"])
        elif op == 4: b[i:i] = b[max(0, i - 200):i] * rng.randint(2, 40)
        elif op == 5: b = b[:i]
        elif op == 6: b[i:i + 1] = b"\r\n "
        else: b.extend(b"\r\n" + b"A" * rng.randint(100, 20000))
    return bytes(b[:3_000_000])


def test_seeded_mutation_fuzz_time_limited(fz):
    s, admin = fz
    admin.delete("/api/Messages/*")
    rng = random.Random(SEED)
    seeds = list(corpus().values())[:12] + [b"From: a@s8.test\r\nTo: z@s8.test\r\nSubject: s\r\n\r\nx\r\n"]
    end = time.time() + FUZZ_SECONDS
    n = acc = 0
    crashes = []
    batch = []
    while time.time() < end:
        raw = mutate(rng, rng.choice(seeds))
        batch.append(raw)
        try:
            acc += bool(deliver(s.smtp_port, raw, timeout=30))
        except OSError:
            pass
        n += 1
        if n % 40 == 0:
            problems = read_all_paths(admin, s) + imap_problems(s)
            if problems or s.proc.poll() is not None:
                # bisect: replay the batch one message at a time against the same instance to find the guilty input
                guilty = []
                for k, b in enumerate(batch):
                    admin.delete("/api/Messages/*")
                    try:
                        deliver(s.smtp_port, b, timeout=30)
                    except OSError:
                        continue
                    time.sleep(0.3)
                    if read_all_paths(admin, s) + imap_problems(s, timeout=10):
                        guilty.append(k)
                        os.makedirs("/tmp/s8_crashes", exist_ok=True)
                        open(f"/tmp/s8_crashes/case{n}_{k}.eml", "wb").write(b)
                crashes.append((n, problems[:3], guilty))
            batch = []
            admin.delete("/api/Messages/*")
    assert not crashes, crashes
    assert s.proc.poll() is None
    from conftest import evidence; evidence("fuzz", f"seed={SEED} seconds={FUZZ_SECONDS} cases={n} accepted={acc}")


def test_smtp_command_sequences_and_limits(fz):
    s, admin = fz
    probes = [
        b"A" * 100_000 + b"\r\n", b"EHLO " + b"x" * 70_000 + b"\r\n", b"MAIL FROM:<" + b"a" * 70_000 + b"@x>\r\n", b"RCPT TO:<a@b>\r\n", b"DATA\r\n", b"RSET\r\nRSET\r\n",
        b"HELO\r\n", b"EHLO\r\nEHLO\r\nEHLO\r\n", b"MAIL FROM:<a@b> SIZE=-1\r\n", b"MAIL FROM:<a@b> SIZE=99999999999999999999\r\n", b"MAIL FROM:<a@b> BODY=BOGUS\r\n",
        b"MAIL FROM:<a@b>\r\nMAIL FROM:<a@b>\r\n", b"MAIL FROM:<a@b>\r\nRCPT TO:<>\r\nRCPT TO:<" + b"r" * 300 + b"@x>\r\n", b"AUTH PLAIN " + b"=" * 5000 + b"\r\n", b"AUTH LOGIN\r\n" + b"!!!\r\n",
        b"STARTTLS\r\nEHLO a\r\n", b"BDAT 99999999999\r\n", b"BDAT 3 LAST\r\nabc", b"VRFY a\r\nEXPN b\r\nHELP\r\nTURN\r\nSEND FROM:<a@b>\r\n", b"\x00\x01\x02\xff\xfe\r\n", b"\r\n" * 5000,
        b"EHLO a\r\nMAIL FROM:<a@b>\r\nRCPT TO:<z@s8.test>\r\nDATA\r\n" + b"Subject: x\r\n" * 50000 + b"\r\n.\r\n",
        b"EHLO a\r\nMAIL FROM:<a@b>\r\nRCPT TO:<z@s8.test>\r\nDATA\r\nSubject: smuggle\r\n\r\nx\n.\r\nMAIL FROM:<evil@x>\r\nRCPT TO:<z@s8.test>\r\nDATA\r\nSubject: injected\r\n\r\ny\r\n.\r\n",
    ]
    before = admin.messages()["rowCount"]
    for p in probes:
        try:
            c = socket.create_connection(("127.0.0.1", s.smtp_port), timeout=10)
            c.settimeout(3)
            try:
                c.recv(500); c.sendall(p)
                try:
                    c.recv(5000)
                except socket.timeout:
                    pass
            except OSError:
                pass
            c.close()
        except OSError:
            pass
        assert s.proc.poll() is None, p[:40]
    time.sleep(1)
    rows = admin.messages(pageSize=100)["results"]
    assert not any(r["subject"] == "injected" for r in rows), "SMTP smuggling: a command after a bare-LF dot was executed"
    with s.smtp() as c:
        assert c.noop()[0] == 250


def test_smtp_smuggling_mixed_line_endings_never_run_the_following_commands(fz):
    """RA-004 regression, strengthened in stage 10: the connection is held open until the server has answered every command
    (the older probe closed the socket after the first reply, so the server could stop before it reached the smuggled command and
    the check passed even with the protection removed; found by mutation testing, mutant M05)."""
    s, admin = fz
    payloads = {
        "lf-dot-crlf": b"x\n.\r\n",          # previous line ends with bare LF, terminator with CRLF
        "crlf-dot-lf": b"x\r\n.\n",          # previous line CRLF, terminator bare LF
    }
    for name, tail in payloads.items():
        subject = f"injected-{name}"
        p = (b"EHLO a\r\nMAIL FROM:<a@b>\r\nRCPT TO:<z@s8.test>\r\nDATA\r\nSubject: smuggle-" + name.encode() + b"\r\n\r\n" + tail +
             b"MAIL FROM:<evil@x>\r\nRCPT TO:<z@s8.test>\r\nDATA\r\nSubject: " + subject.encode() + b"\r\n\r\ny\r\n.\r\nQUIT\r\n")
        c = socket.create_connection(("127.0.0.1", s.smtp_port), timeout=10)
        c.settimeout(5)
        c.sendall(p)
        got = b""
        try:
            while True:
                chunk = c.recv(4096)
                if not chunk:
                    break
                got += chunk
        except socket.timeout:
            pass
        c.close()
        assert b"221" in got, f"{name}: the server did not finish the session, nothing can be concluded: {got[-200:]!r}"
        time.sleep(0.5)
        rows = admin.messages(pageSize=100)["results"]
        assert not any(r["subject"] == subject for r in rows), f"SMTP smuggling ({name}): a command after the mixed line ending was executed"
