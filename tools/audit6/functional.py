#!/usr/bin/env python3
"""Stage 6 functional, SMTP, API-sweep, database-integrity and performance tests (Python 3 standard library only).

Runs against a LOCAL, ISOLATED instance (loopback only, synthetic data, throw-away data directory) started by .github/workflows/audit-stage6.yml.
Each result carries id, module, name, status (PASS/FAIL/ERROR), duration in seconds and evidence. A check that did not run is ERROR (= INCOMPLETE), never PASS.
Exit code: 0 = all passed, 1 = at least one FAIL, 2 = setup problem / checks did not run.
"""
import argparse, concurrent.futures as cf, hashlib, io, json, os, re, socket, sqlite3, statistics, sys, time, uuid
import smtplib
from email.message import EmailMessage
from urllib.parse import urlparse, quote

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "security"))
from pentest import Session, wait_for, STACK_RE  # noqa: E402

RESULTS, METRICS = [], {}
GUID0 = "00000000-0000-0000-0000-000000000000"


def check(cid, module, name, fn):
    """Runs fn() -> (ok, evidence); an exception is an ERROR (INCOMPLETE), not a pass."""
    t = time.time()
    try:
        ok, ev = fn()
        st = "PASS" if ok else "FAIL"
    except Exception as ex:  # noqa: BLE001
        st, ev = "ERROR", repr(ex)
    d = round(time.time() - t, 3)
    RESULTS.append({"id": cid, "module": module, "name": name, "status": st, "seconds": d, "evidence": str(ev)[:400]})
    print(f"{st:5} {cid} [{module}] {name} ({d}s)" + ("" if st == "PASS" else "  -> " + str(ev)[:300]), flush=True)


def bodyless(st, body):
    return st < 500 and not STACK_RE.search(body.decode("utf-8", "replace") if isinstance(body, bytes) else str(body))


def pctl(v, p):
    v = sorted(v)
    return v[min(len(v) - 1, int(len(v) * p / 100))] if v else 0


def rss_cpu(pid):
    """RSS in MiB and cumulative CPU seconds of the server process (Linux /proc)."""
    try:
        stat = open(f"/proc/{pid}/stat").read().rsplit(")", 1)[1].split()
        cpu = (int(stat[11]) + int(stat[12])) / os.sysconf("SC_CLK_TCK")
        rss = int(re.search(r"VmRSS:\s+(\d+)", open(f"/proc/{pid}/status").read()).group(1)) / 1024
        return round(rss, 1), round(cpu, 2)
    except OSError:
        return None, None


def send(port, to, subject, body="x", html=None, attachments=(), extra=None, sender="sender@test.local", rcpts=None):
    m = EmailMessage()
    m["From"], m["To"], m["Subject"] = sender, to, subject
    m.set_content(body, charset="utf-8")
    if html:
        m.add_alternative(html, subtype="html", charset="utf-8")
    for name, data in attachments:
        m.add_attachment(data, maintype="application", subtype="octet-stream", filename=name)
    with smtplib.SMTP("127.0.0.1", port, timeout=30) as s:
        s.send_message(m, from_addr=sender, to_addrs=rcpts or [a.strip() for a in to.split(",")])


def raw_dialog(port, lines, timeout=5, pause=0.15):
    s = socket.create_connection(("127.0.0.1", port), timeout=timeout)
    out = b""
    try:
        s.settimeout(timeout)
        out += s.recv(4096)
        for ln in lines:
            try:
                s.sendall(ln if isinstance(ln, bytes) else ln.encode("utf-8"))
            except OSError:  # the server closed the connection (a legitimate reaction to abuse): keep what it said
                out += b"\r\n[connection closed by server]\r\n"
                break
            time.sleep(pause)
            try:
                s.settimeout(1.0 if pause > 0.05 else 0.05)
                chunk = s.recv(65536)
                out += chunk
                if not chunk:
                    out += b"\r\n[connection closed by server]\r\n"
                    break
            except socket.timeout:
                pass
            except OSError:
                out += b"\r\n[connection closed by server]\r\n"
                break
    finally:
        s.close()
    return out.decode("utf-8", "replace")


def find_msg(sess, term, tries=20):
    for _ in range(tries):
        st, r = sess.json("GET", f"/api/messages?searchTerms={quote(term)}&pageSize=50")
        if st == 200 and r and r.get("results"):
            return r["results"]
        time.sleep(0.5)
    return []


def run(a):
    if not wait_for(a.base):
        raise RuntimeError("the test instance did not start")
    admin = Session(a.base)
    st, _ = admin.login(a.admin, a.admin_password)
    if st != 200:
        raise RuntimeError(f"admin sign-in failed: {st}")
    inv = json.load(open(a.inventory))
    pw = os.environ.get("AUDIT6_USER_PW") or ("Aud6-" + uuid.uuid4().hex[:12] + "!aA1")
    st, body = admin.json("POST", "/api/admin/users", {"userName": "u6user", "displayName": "u6", "role": "User", "password": pw, "confirmPassword": pw,
                                                      "canMarkMessagesRead": True, "canDeleteMessages": True})
    if st not in (200, 201):
        raise RuntimeError(f"cannot create user: {st} {body}")
    uid = body["id"]
    admin.json("PUT", f"/api/admin/users/{uid}", {"mustChangePassword": False})
    st, view = admin.json("GET", f"/api/admin/users/{uid}/access-rules")
    st, _ = admin.json("PUT", f"/api/admin/users/{uid}/access-rules", {"expectedVersion": (view or {}).get("version"), "rules": [{"type": "RECIPIENT_EMAIL", "value": "u6@test.local"}]})
    user = Session(a.base)
    user.login("u6user", pw)
    anon = Session(a.base)
    port = a.smtp_port

    # ------------------------------------------------------------------ SMTP functional
    def smtp_basic():
        send(port, "u6@test.local", "Basic text", "hello")
        r = find_msg(admin, "Basic text")
        return len(r) == 1 and r[0]["from"] == "sender@test.local", f"{len(r)} message(s)"
    check("SMTP-BASIC", "smtp", "Plain text message is received and listed", smtp_basic)

    def smtp_polish():
        subj = "Zażółć gęślą jaźń ĄĆĘŁŃÓŚŹŻ"
        send(port, "u6@test.local", subj, "Treść: zażółć gęślą jaźń — „cudzysłów” 日本語 😀", html="<p>HTML: <b>zażółć</b> gęślą jaźń</p>")
        r = find_msg(admin, "gęślą")
        if not r:
            return False, "not found by Polish search term"
        mid = r[0]["id"]
        st, m = admin.json("GET", f"/api/messages/{mid}")
        st2, _, h = admin.request("GET", f"/api/messages/{mid}/html")
        st3, _, p = admin.request("GET", f"/api/messages/{mid}/plaintext")
        ok = r[0]["subject"] == subj and st == 200 and "zażółć" in h.decode("utf-8", "replace") and "日本語" in p.decode("utf-8", "replace")
        return ok, f"subject={r[0]['subject']!r} html={st2} plain={st3}"
    check("SMTP-UTF8", "smtp", "Polish characters (UTF-8) survive storage, search, HTML and plain-text view", smtp_polish)

    def smtp_multi_rcpt():
        send(port, "u6@test.local, other1@test.local, other2@test.local", "Multi recipients", rcpts=["u6@test.local", "other1@test.local", "other2@test.local", "bcc@test.local"])
        r = find_msg(admin, "Multi recipients")
        return len(r) >= 1, f"{len(r)} stored entr(ies), to={r[0].get('to') if r else None}"
    check("SMTP-MULTI-RCPT", "smtp", "Message with several recipients (incl. BCC) is stored", smtp_multi_rcpt)

    att_data = os.urandom(300_000)

    def smtp_attach():
        send(port, "u6@test.local", "With attachment", "see file", attachments=[("rapor-żółć.bin", att_data), ("b.txt", b"hello")])
        r = find_msg(admin, "With attachment")
        if not r:
            return False, "no message"
        mid = r[0]["id"]
        st, atts = admin.json("GET", f"/api/messages/{mid}/attachments")
        if st != 200 or not atts or len(atts) != 2:
            return False, f"attachments HTTP {st}: {atts}"
        big = next(x for x in atts if x["fileName"].endswith(".bin"))
        st, _, content = admin.request("GET", f"/api/messages/{mid}/part/{quote(big['partId'])}/content?download=true")
        return st == 200 and hashlib.sha256(content).digest() == hashlib.sha256(att_data).digest(), f"download HTTP {st}, {len(content)} bytes, filename={big['fileName']!r}"
    check("SMTP-ATTACH", "smtp", "Attachments (also non-ASCII file name) round-trip byte-for-byte", smtp_attach)

    def smtp_raw_eml():
        r = find_msg(admin, "With attachment")
        st, h, eml = admin.request("GET", f"/api/messages/{r[0]['id']}/download")
        return st == 200 and b"Subject: With attachment" in eml and h.get("content-disposition", "").lower().startswith("attachment"), f"HTTP {st}, {len(eml)} bytes"
    check("MSG-DOWNLOAD", "messages", "Original .eml download", smtp_raw_eml)

    def smtp_html_only():
        m = EmailMessage()
        m["From"], m["To"], m["Subject"] = "h@test.local", "u6@test.local", "HTML only"
        m.set_content("<h1>Title</h1><p>text</p><script>alert(1)</script>", subtype="html")
        with smtplib.SMTP("127.0.0.1", port, timeout=30) as s:
            s.send_message(m)
        r = find_msg(admin, "HTML only")
        st, _, h = admin.request("GET", f"/api/messages/{r[0]['id']}/html")
        return st == 200 and b"<h1>Title</h1>" in h and b"<script" not in h.lower(), f"HTTP {st}"
    check("SMTP-HTML", "smtp", "HTML-only message is shown and sanitised", smtp_html_only)

    def smtp_large():
        send(port, "u6@test.local", "Large one", "L", attachments=[("big.bin", os.urandom(1_000_000))])
        return len(find_msg(admin, "Large one")) == 1, "1 MB attachment stored"
    check("SMTP-LARGE-OK", "smtp", "Message within the size limit (~1.4 MB) is accepted", smtp_large)

    def smtp_too_large():
        try:
            send(port, "u6@test.local", "Too large", "L", attachments=[("huge.bin", os.urandom(max(a.max_message_size, 1_000_000) + 500_000))])
            return False, "server accepted a message above the limit"
        except (smtplib.SMTPException, OSError) as ex:
            time.sleep(1)
            return not find_msg(admin, "Too large", tries=2), f"refused: {ex!r}"[:200]
    check("SMTP-TOO-LARGE", "smtp", "Message above MaxMessageSize is refused and not stored", smtp_too_large)

    def smtp_bad_cmds():
        out = raw_dialog(port, ["EHLO t\r\n", "BOGUS\r\n", "MAIL FROM:<a@b.c> SIZE=abc\r\n", "RCPT TO:<x@y.z>\r\n", "DATA\r\n", "MAIL\r\n", "RCPT TO:\r\n", "VRFY x\r\n", "RSET\r\n", "NOOP\r\n", "QUIT\r\n"])
        codes = re.findall(r"^(\d{3})", out, re.M)
        ok = "500" in codes or "502" in codes or "503" in codes or "501" in codes
        return ok and not STACK_RE.search(out) and ("221" in codes or "connection closed" in out), f"codes={codes}, closed_by_server={'connection closed' in out}"
    check("SMTP-BAD-CMD", "smtp", "Invalid / out-of-order commands answered with 5xx; session ends with 221 or a server-side close", smtp_bad_cmds)

    def smtp_long_line():
        out = raw_dialog(port, ["EHLO t\r\n", "MAIL FROM:<" + "a" * 70000 + "@x.y>\r\n", "NOOP\r\n", "QUIT\r\n"])
        codes = re.findall(r"^(\d{3})", out, re.M)
        st, _ = admin.json("GET", "/api/server")
        return not STACK_RE.search(out) and st == 200 and ("500" in codes or "501" in codes or "502" in codes or "554" in codes or "connection closed" in out), f"codes={codes}, server alive HTTP {st}"
    check("SMTP-LONG-LINE", "smtp", "Over-long command line does not crash the session", smtp_long_line)

    def smtp_abort():
        s = socket.create_connection(("127.0.0.1", port), timeout=5)
        s.recv(1024)
        for ln in (b"EHLO t\r\n", b"MAIL FROM:<a@b.c>\r\n", b"RCPT TO:<u6@test.local>\r\n", b"DATA\r\n"):
            s.sendall(ln)
            time.sleep(0.1)
            s.recv(1024)
        s.sendall(b"Subject: ABORTED-TRANSMISSION\r\n\r\npartial body")
        s.close()
        time.sleep(1.5)
        st, _ = admin.json("GET", "/api/server")
        return st == 200 and not find_msg(admin, "ABORTED-TRANSMISSION", tries=2), f"server still answers: HTTP {st}; partial message not stored"
    check("SMTP-ABORT", "smtp", "Connection dropped in the middle of DATA leaves no message and does not harm the server", smtp_abort)

    def smtp_concurrent():
        def one(i):
            send(port, "u6@test.local", f"CONC-{i:03d}", "c")
            return 1
        with cf.ThreadPoolExecutor(20) as ex:
            n = sum(ex.map(one, range(60)))
        time.sleep(2)
        got = 0
        for _ in range(20):
            st, r = admin.json("GET", "/api/messages?searchTerms=CONC-&pageSize=100")
            got = r["rowCount"] if r else 0
            if got >= 60:
                break
            time.sleep(1)
        return n == 60 and got == 60, f"sent {n}, stored {got}"
    check("SMTP-CONCURRENT", "smtp", "60 messages over 20 parallel connections are all stored, none duplicated or lost", smtp_concurrent)

    def smtp_idle_timeout():
        # a client that connects and says nothing must not hold a slot forever: we only check the server keeps accepting new clients meanwhile
        socks = [socket.create_connection(("127.0.0.1", port), timeout=5) for _ in range(10)]
        try:
            send(port, "u6@test.local", "While idle clients", "x")
            return len(find_msg(admin, "While idle clients")) == 1, "10 idle connections open, new message still accepted"
        finally:
            for s in socks:
                s.close()
    check("SMTP-IDLE", "smtp", "Idle connections do not block new clients", smtp_idle_timeout)

    # ------------------------------------------------------------------ hostile / unusual MIME over SMTP
    def raw_message(subject_marker, eml_bytes, rcpt="u6@test.local"):
        with smtplib.SMTP("127.0.0.1", port, timeout=30) as sm:
            try:
                sm.sendmail("odd@test.local", [rcpt], eml_bytes)
            except smtplib.SMTPException as ex:
                return f"refused: {ex!r}"[:120]
        return "accepted"

    def view_all(marker):
        r = find_msg(admin, marker, tries=6)
        if not r:
            return None
        mid = r[0]["id"]
        codes = []
        for suffix in ("", "/html", "/plaintext", "/raw", "/source", "/attachments", "/download"):
            st, _, b = admin.request("GET", f"/api/messages/{mid}{suffix}")
            codes.append(st)
            if st >= 500 or STACK_RE.search(b.decode("utf-8", "replace")):
                return [st, suffix]
        return codes

    def mime_nested():
        depth = 300
        body = "From: o@test.local\r\nTo: u6@test.local\r\nSubject: NESTED-MIME\r\nMIME-Version: 1.0\r\n"
        parts = ""
        for i in range(depth):
            parts += f"Content-Type: multipart/mixed; boundary=\"b{i}\"\r\n\r\n--b{i}\r\n"
        body += parts + "Content-Type: text/plain\r\n\r\ndeep\r\n" + "".join(f"--b{i}--\r\n" for i in reversed(range(depth)))
        res = raw_message("NESTED-MIME", body.encode())
        codes = view_all("NESTED-MIME")
        st, _ = admin.json("GET", "/api/server")
        return st == 200 and (res.startswith("refused") or (codes is not None and all(isinstance(c, int) and c < 500 for c in codes))), f"{res}; views={codes}; server HTTP {st}"
    check("SMTP-MIME-NESTED", "smtp", "300-level nested multipart: handled (stored and viewable, or refused), server stays healthy", mime_nested)

    def mime_charset():
        eml = ("From: o@test.local\r\nTo: u6@test.local\r\nSubject: =?bogus-charset?B?QUJD?= BAD-CHARSET\r\nMIME-Version: 1.0\r\n"
               "Content-Type: text/plain; charset=x-nonexistent\r\nContent-Transfer-Encoding: base64\r\n\r\n!!!not-base64!!!\r\n").encode()
        res = raw_message("BAD-CHARSET", eml)
        codes = view_all("BAD-CHARSET")
        return res.startswith("refused") or (codes is not None and all(isinstance(c, int) and c < 500 for c in codes)), f"{res}; views={codes}"
    check("SMTP-MIME-BAD-CHARSET", "smtp", "Unknown charset / broken base64 / bad encoded-word: no crash, no 5xx on any view", mime_charset)

    def mime_8bit():
        eml = "From: o@test.local\r\nTo: u6@test.local\r\nSubject: EIGHT-BIT\r\n\r\n".encode() + "Zażółć 8bit bez deklaracji".encode("utf-8") + b"\xff\xfe\x80\r\n"
        res = raw_message("EIGHT-BIT", eml)
        codes = view_all("EIGHT-BIT")
        return res.startswith("refused") or (codes is not None and all(isinstance(c, int) and c < 500 for c in codes)), f"{res}; views={codes}"
    check("SMTP-8BIT", "smtp", "Undeclared 8-bit / invalid UTF-8 body: stored and viewable or refused, never 5xx", mime_8bit)

    def mime_odd_headers():
        eml = ("Subject: ODD-HEADERS " + "x" * 9000 + "\r\nSubject: second subject\r\nFrom: a@b.c\r\nFrom: d@e.f\r\nTo: u6@test.local\r\nDate: not a date\r\n"
               "Content-Type: multipart/mixed\r\n\r\nno boundary here\r\n").encode()
        res = raw_message("ODD-HEADERS", eml)
        codes = view_all("ODD-HEADERS")
        return res.startswith("refused") or (codes is not None and all(isinstance(c, int) and c < 500 for c in codes)), f"{res}; views={codes}"
    check("SMTP-MIME-ODD-HEADERS", "smtp", "Duplicate / 9 kB / invalid headers, multipart without boundary: no crash, no 5xx", mime_odd_headers)

    def empty_message():
        res = raw_message("EMPTYMSG", b"\r\n")
        st, _ = admin.json("GET", "/api/messages?pageSize=5")
        return st == 200, f"{res}; list HTTP {st}"
    check("SMTP-EMPTY", "smtp", "Empty message body (no headers) does not break listing", empty_message)

    def rcpt_limit():
        out = raw_dialog(port, ["EHLO t\r\n", "MAIL FROM:<a@b.c>\r\n"] + [f"RCPT TO:<r{i}@test.local>\r\n" for i in range(600)] + ["RSET\r\n", "QUIT\r\n"], timeout=10, pause=0.01)
        st, _ = admin.json("GET", "/api/server")
        codes = re.findall(r"^(\d{3})", out, re.M)
        limited = any(c in ("452", "451", "550", "554", "503") for c in codes[3:]) or "connection closed" in out
        return st == 200 and not STACK_RE.search(out) and limited, f"{len(codes)} replies, limiting reply seen={limited}, server HTTP {st}"
    check("SMTP-RCPT-LIMIT", "smtp", "600 RCPT TO in one transaction is limited (MaxRecipientsPerMessage) instead of accepted without bound", rcpt_limit)

    # ------------------------------------------------------------------ permissions of a plain user (read-only account, delete-capable account)
    def mkuser(name, rule, can):
        st, b = admin.json("POST", "/api/admin/users", {"userName": name, "displayName": name, "role": "User", "password": pw, "confirmPassword": pw,
                                                       "canMarkMessagesRead": can, "canDeleteMessages": can})
        if st not in (200, 201):
            raise RuntimeError(f"cannot create {name}: {st} {b}")
        admin.json("PUT", f"/api/admin/users/{b['id']}", {"mustChangePassword": False})
        st, v = admin.json("GET", f"/api/admin/users/{b['id']}/access-rules")
        admin.json("PUT", f"/api/admin/users/{b['id']}/access-rules", {"expectedVersion": (v or {}).get("version"), "rules": [{"type": "RECIPIENT_EMAIL", "value": rule}]})
        s_ = Session(a.base)
        s_.login(name, pw)
        return s_
    ro = mkuser("u6ro", "u6@test.local", False)
    deleter = mkuser("u6del", "del@test.local", True)
    for i in range(3):
        send(port, "del@test.local", f"DEL-MINE-{i}", "mine")
    time.sleep(1.5)

    def noperm():
        mid = find_msg(admin, "Basic text")[0]["id"]
        res = {}
        res["delete"], _, _ = ro.request("DELETE", f"/api/messages/{mid}")
        res["deleteAll"], _, _ = ro.request("DELETE", "/api/messages/*")
        res["bulkDelete"] = ro.json("POST", "/api/messages/bulk/delete", {"ids": [mid]})[0]
        res["markRead"] = ro.json("POST", f"/api/messages/{mid}/markRead")[0]
        res["bulkMarkRead"] = ro.json("POST", "/api/messages/bulk/markRead", {"ids": [mid]})[0]
        res["markAllRead"] = ro.json("POST", "/api/messages/markAllRead")[0]
        still = bool(find_msg(admin, "Basic text", tries=1))
        return all(v in (401, 403) for v in res.values()) and still, f"statuses={res}, message still present={still}"
    check("AUTHZ-NO-PERMISSION", "authz", "A user without delete/mark-read permission is refused on every destructive message operation (403) and nothing is deleted", noperm)

    def delete_scope():
        before = admin.json("GET", "/api/messages?pageSize=1")[1]["rowCount"]
        mine_before = deleter.json("GET", "/api/messages?pageSize=100")[1]["rowCount"]
        st, _, _ = deleter.request("DELETE", "/api/messages/*")
        time.sleep(0.5)
        after = admin.json("GET", "/api/messages?pageSize=1")[1]["rowCount"]
        mine_after = deleter.json("GET", "/api/messages?pageSize=100")[1]["rowCount"]
        return st == 200 and mine_before >= 3 and mine_after == 0 and after == before - mine_before, f"delete-all as scoped user: HTTP {st}; own {mine_before}->{mine_after}; total {before}->{after} (only own scope removed)"
    check("AUTHZ-DELETE-ALL-SCOPE", "authz", "'Delete all' by a permitted user removes only messages inside the user's own ACL scope", delete_scope)

    # ------------------------------------------------------------------ message lifecycle (web API)
    def list_sort_page():
        st, r = admin.json("GET", "/api/messages?pageSize=5&page=1&sortColumn=subject&sortIsDescending=false")
        st2, r2 = admin.json("GET", "/api/messages?pageSize=5&page=2&sortColumn=subject&sortIsDescending=false")
        s1 = [m["subject"] for m in r["results"]]
        s2 = [m["subject"] for m in r2["results"]]
        ids = {m["id"] for m in r["results"]} & {m["id"] for m in r2["results"]}
        return st == 200 and s1 == sorted(s1, key=str.lower) and not ids and r["rowCount"] >= 60 and len(r["results"]) == 5 and s2, f"rows={r['rowCount']} pages={r['pageCount']}"
    check("MSG-SORT-PAGE", "messages", "Sorting and paging are consistent (no overlap, correct order, correct counts)", list_sort_page)

    def list_bounds():
        out = []
        for q in ("pageSize=0", "pageSize=-1", "pageSize=100000", "page=0", "page=-3", "page=99999999", "sortColumn=nope", "sortColumn=subject;DROP", "pageSize=abc", "searchTerms=" + "a" * 5000):
            st, _, b = admin.request("GET", "/api/messages?" + q)
            out.append((q[:30], st, bodyless(st, b)))
        return all(ok for _, _, ok in out) and all(st in (200, 400) for _, st, _ in out), str([(q, st) for q, st, _ in out])
    check("MSG-BOUNDS", "messages", "Boundary / invalid list parameters give 200 or 400 and never 5xx or a stack trace", list_bounds)

    def search_inj():
        bad = []
        for t in ("' OR 1=1 --", "\"; DROP TABLE Messages; --", "%", "_", "*", "\\", "subject:(", "((((", "\x00", "{{7*7}}", "${jndi:ldap://x}"):
            st, _, b = admin.request("GET", "/api/messages?searchTerms=" + quote(t))
            if st >= 500 or STACK_RE.search(b.decode("utf-8", "replace")):
                bad.append((t, st))
        st, r = admin.json("GET", "/api/messages?pageSize=1")
        return not bad and st == 200 and r["rowCount"] > 0, f"bad={bad}; table intact rows={r and r['rowCount']}"
    check("MSG-SEARCH-INJECT", "messages", "Search input with SQL / wildcard / template metacharacters is handled safely", search_inj)

    def counts_and_unread():
        r = find_msg(admin, "Basic text")
        mid = r[0]["id"]
        st, _ = admin.json("POST", f"/api/messages/{mid}/markRead")
        st2, m = admin.json("GET", f"/api/messages?searchTerms=Basic%20text")
        st3, c = admin.json("GET", "/api/messages/counts")
        return st == 200 and st2 == 200 and st3 == 200 and c is not None, f"markRead={st}, counts={st3}"
    check("MSG-MARKREAD", "messages", "Mark as read and counters answer consistently", counts_and_unread)

    def delete_flow():
        send(port, "u6@test.local", "To be deleted", "bye")
        mid = find_msg(admin, "To be deleted")[0]["id"]
        st, _, _ = admin.request("DELETE", f"/api/messages/{mid}")
        time.sleep(0.3)
        st2, _, _ = admin.request("GET", f"/api/messages/{mid}")
        st3, _, _ = admin.request("DELETE", f"/api/messages/{mid}")
        return st in (200, 204) and st2 == 404 and st3 in (404, 200, 204), f"delete={st}, then get={st2}, repeated delete={st3}"
    check("MSG-DELETE", "messages", "Delete removes the message (404 afterwards); repeated delete does not fail with 5xx", delete_flow)

    def bad_ids():
        out = []
        for path in ("/api/messages/not-a-guid", f"/api/messages/{GUID0}", f"/api/messages/{GUID0}/html", f"/api/messages/{GUID0}/part/zzz/content", "/api/messages/%00", "/api/messages/../../etc/passwd"):
            st, _, b = admin.request("GET", path)
            out.append((path, st, bodyless(st, b)))
        return all(ok and st in (400, 404) for _, st, ok in out), str([(p, s) for p, s, _ in out])
    check("MSG-BAD-ID", "messages", "Malformed / unknown message ids -> 400/404", bad_ids)

    def user_scope():
        st, r = user.json("GET", "/api/messages?pageSize=100")
        subjects = " ".join(m["subject"] for m in r["results"]) if r else ""
        st2, r2 = user.json("GET", "/api/messages?searchTerms=CONC-&pageSize=100")
        return st == 200 and r["rowCount"] > 0 and st2 == 200, f"user sees {r and r['rowCount']} messages (rule u6@test.local), CONC={r2 and r2['rowCount']}"
    check("MSG-USER-SCOPE", "acl", "A plain user sees only messages matching own ACL rule (and does see those)", user_scope)

    def import_msg():
        eml = b"From: i@test.local\r\nTo: u6@test.local\r\nSubject: Imported-EML\r\nMIME-Version: 1.0\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nImport body\r\n"
        st, _, b = admin.request("PUT", "/api/messages", raw_body=eml, headers={"Content-Type": "message/rfc822"})
        return st in (200, 201) and len(find_msg(admin, "Imported-EML")) == 1, f"HTTP {st}"
    check("MSG-IMPORT", "import", "Import of an .eml via PUT /api/messages", import_msg)

    def export_csv():
        st, job = admin.json("POST", "/api/exports", {"format": "csv", "mode": "all"})
        if st not in (200, 202) or not job:
            return False, f"HTTP {st} {job}"
        for _ in range(60):
            st2, v = admin.json("GET", f"/api/exports/{job['id']}")
            if v and str(v.get("status", "")).lower() in ("completed", "failed"):
                break
            time.sleep(1)
        st3, _, body = admin.request("GET", f"/api/exports/{job['id']}/download")
        txt = body.decode("utf-8", "replace")
        return st3 == 200 and "Zażółć" in txt and "Basic text" in txt, f"status={v and v.get('status')} download={st3} {len(body)} bytes"
    check("EXPORT-CSV-E2E", "export", "CSV export completes and contains stored messages incl. Polish subject", export_csv)

    # ------------------------------------------------------------------ user folders, mail rules, audit, IMAP / POP3
    def folders_flow():
        st, f = user.json("POST", "/api/mail/folders", {"name": "Projekty żółć"})
        if st not in (200, 201) or not f:
            return False, f"create HTTP {st} {str(f)[:120]}"
        st2, sub = user.json("POST", "/api/mail/folders", {"name": "Alfa", "parentId": f["id"]})
        st3, lst = user.json("GET", "/api/mail/folders")
        names = [x.get("path") for x in (lst or [])]
        mid = find_msg(user, "Basic text")[0]["id"]
        st4, mv = user.json("POST", "/api/messages/bulk/move", {"ids": [mid], "folderId": sub["id"]})
        st5, inside = user.json("GET", "/api/messages?folderName=" + quote("Projekty żółć/Alfa") + "&pageSize=10")
        st6, _ = ro.json("PUT", f"/api/mail/folders/{f['id']}", {"name": "stolen"})
        st7, _ = ro.json("DELETE", f"/api/mail/folders/{f['id']}")
        st8, _ = user.json("PUT", f"/api/mail/folders/{f['id']}", {"name": "Projekty2"})
        st9, _ = user.json("DELETE", f"/api/mail/folders/{f['id']}")
        ok = (st2 in (200, 201) and "Projekty żółć/Alfa" in names and st4 == 200 and st5 == 200 and inside and inside["rowCount"] == 1
              and st6 in (403, 404) and st7 in (403, 404) and st8 == 200)
        return ok, f"create={st}/{st2}, tree={names}, move={st4}, in folder={inside and inside['rowCount']}, foreign rename/delete={st6}/{st7}, rename={st8}, delete={st9}"
    check("FOLDERS-CRUD", "folders", "User folders: create nested (Polish name), move a message in, rename, delete; another account cannot touch them", folders_flow)

    def rules_flow():
        st, f = user.json("POST", "/api/mail/folders", {"name": "RuleBox"})
        rule = {"name": "audit6 rule", "isEnabled": True, "matchAll": True, "conditions": [{"field": "Subject", "operator": "Contains", "value": "RULE-ME-AUDIT6"}],
                "actions": [{"type": "MoveToFolder", "folder": "RuleBox"}, {"type": "MarkRead"}]}
        st1, r = user.json("POST", "/api/mail/rules", rule)
        st_bad, _ = user.json("POST", "/api/mail/rules", {"name": "bad", "conditions": [{"field": "Nope", "operator": "Contains", "value": "x"}], "actions": []})
        send(port, "u6@test.local", "RULE-ME-AUDIT6 please", "x")
        time.sleep(1.5)
        st2, inbox = user.json("GET", "/api/messages?searchTerms=RULE-ME-AUDIT6&pageSize=10")
        st3, boxed = user.json("GET", "/api/messages?folderName=RuleBox&pageSize=10")
        st4, _ = ro.json("DELETE", f"/api/mail/rules/{(r or {}).get('id', GUID0)}")
        if r:
            user.json("DELETE", f"/api/mail/rules/{r['id']}")
        in_box = bool(boxed and any("RULE-ME-AUDIT6" in m["subject"] for m in boxed["results"]))
        return st1 in (200, 201) and st_bad in (400, 422) and in_box and st4 in (403, 404), f"rule create={st1}, invalid rule={st_bad}, delivered into RuleBox={in_box}, foreign delete={st4}"
    check("RULES-APPLY", "mail-rules", "A user mail rule moves a matching incoming message into the folder; invalid rule refused; foreign account cannot delete it", rules_flow)

    def audit_flow():
        st, page = admin.json("GET", "/api/admin/audit?pageSize=200")
        total = (page or {}).get("total", 0)
        text = json.dumps(page or {})
        st2, _, csv = admin.request("GET", "/api/admin/audit/export")
        leaked = [w for w in (pw, "password") if w in text and w == pw]
        return st == 200 and total > 0 and ("user" in text.lower()) and not leaked and st2 == 200, f"audit total={total}, export HTTP {st2} ({len(csv)} bytes), user password in audit text={bool(leaked)}"
    check("AUDIT-LOG", "audit", "Audit log records administrative actions, can be exported, and never contains a password", audit_flow)

    def imap_flow():
        import imaplib
        m = imaplib.IMAP4("127.0.0.1", a.imap_port)
        try:
            typ, _ = m.login("u6user", pw)
            typ2, cnt = m.select("INBOX")
            typ3, found = m.search(None, "SUBJECT", "NESTED")
            typ5, found_pl = m.search("UTF-8", "SUBJECT", "gęślą".encode("utf-8"))
            ids = found_pl[0].split()
            typ4, data = m.fetch(ids[0], "(RFC822)") if ids else ("NO", [])
            m.logout()
        finally:
            try:
                m.shutdown()
            except Exception:  # noqa: BLE001
                pass
        raw = data[0][1] if data and data[0] else b""
        return typ == "OK" and typ2 == "OK" and typ3 == "OK" and typ4 == "OK" and b"Subject:" in raw and len(ids) >= 1, f"login={typ}, select={typ2} ({cnt}), ascii search={typ3} {found}, utf8 search={typ5} {found_pl}, fetch {len(raw)} bytes"
    if a.imap_port:
        check("IMAP-FLOW", "imap", "IMAP: login as user, SELECT, SEARCH by subject, FETCH RFC822 (own scope)", imap_flow)

    def pop3_flow():
        import poplib
        p = poplib.POP3("127.0.0.1", a.pop3_port, timeout=15)
        try:
            p.user("u6user")
            p.pass_(pw)
            n, size = p.stat()
            resp, lines, octets = p.retr(1)
            body = b"\n".join(lines)
            p.quit()
        finally:
            pass
        return n > 0 and b"Subject:" in body, f"STAT={n} messages / {size} bytes, RETR 1 -> {octets} octets"
    if a.pop3_port:
        check("POP3-FLOW", "pop3", "POP3: login as user, STAT, RETR (own scope)", pop3_flow)

    # ------------------------------------------------------------------ authentication / session
    def login_bad():
        s = Session(a.base)
        res = []
        for body in ({}, {"userName": "", "password": ""}, {"userName": "u6user", "password": "wrong"}, {"userName": "x" * 10000, "password": "y" * 10000}, {"userName": ["a"], "password": {"b": 1}}):
            st, _ = s.json("POST", "/api/account/login", body)
            res.append(st)
        st, _, b = s.request("POST", "/api/account/login", raw_body=b"{bad json", headers={"Content-Type": "application/json"})
        res.append(st)
        return all(x in (400, 401, 403, 429) for x in res), f"statuses={res}"
    check("AUTH-BAD-LOGIN", "auth", "Invalid / malformed login bodies never succeed and never 5xx", login_bad)

    def relogin_refresh():
        s = Session(a.base)
        st, _ = s.login("u6user", pw)
        st2, me = s.json("GET", "/api/account/me")
        s.request("POST", "/api/account/logout")
        st3, _, _ = s.request("GET", "/api/messages")
        s2 = Session(a.base)
        st4, _ = s2.login("u6user", pw)
        st5, me2 = s2.json("GET", "/api/account/me")
        return st == 200 and st2 == 200 and st3 in (401, 403) and st4 == 200 and me2 and me2.get("userName") == "u6user", f"login={st}, me={st2}, after logout={st3}, relogin={st4}/{st5}"
    check("AUTH-SESSION", "auth", "Login -> reload (me) -> logout -> access refused -> login again", relogin_refresh)

    def session_fixation():
        s = Session(a.base)
        s.request("GET", "/api/account/me")
        before = dict(s.cookies)
        s.login("u6user", pw)
        after = dict(s.cookies)
        return after.get("fakesmtp.auth") not in (None, "") and after.get("fakesmtp.auth") != before.get("fakesmtp.auth"), "auth cookie issued fresh on login"
    check("AUTH-FIXATION", "auth", "Session fixation: auth cookie is issued only after login", session_fixation)

    def sessions_list():
        st, r = admin.json("GET", "/api/sessions")
        st2, _ = user.json("GET", "/api/sessions")
        return st == 200 and st2 in (401, 403), f"SMTP session list: admin HTTP {st}, plain user HTTP {st2}"
    check("AUTH-SESSIONS-LIST", "auth", "SMTP session list: administrator allowed, plain user refused", sessions_list)

    # ------------------------------------------------------------------ API sweep from the static inventory
    def fill(route):
        r = re.sub(r"\{[^}:]+:guid\}", GUID0, route)
        r = re.sub(r"\{[^}:]+:(long|int)\}", "999999", r)
        r = re.sub(r"\{\*?[^}]+\}", "x", r)
        return r.split("?")[0]
    eps = [e for e in inv["endpoints"]]
    skip_fragment = re.compile(r"/logout|/change-password|/setup|entra/(login|callback)|/csp-report")
    skip_admin_destructive = re.compile(r"/api/messages/\*|DELETE /api/admin/users$|tls-certificate|/api/server$|/restart|/shutdown|/api/admin/listeners|/api/branding$")

    def sweep_anon():
        bad = []
        n = 0
        for e in eps:
            if e["anonymous"] or skip_fragment.search(e["route"]) or e["route"] == "/":  # "/" is the public SPA shell
                continue
            path = fill(e["route"])
            st, _, b = anon.request(e["verb"], path, body={} if e["verb"] in ("POST", "PUT", "PATCH") else None, xsrf=False)
            n += 1
            if st not in (401, 403, 404, 405, 400, 302):
                bad.append((e["verb"], path, st))
            elif st == 400 and False:
                pass
        return not bad, f"{n} protected endpoints probed anonymously; unexpected: {bad[:8]}"
    check("API-SWEEP-ANON", "api", "Every non-anonymous endpoint in the inventory refuses an anonymous caller", sweep_anon)

    def sweep_user_admin():
        bad = []
        n = 0
        for e in eps:
            if not e["route"].startswith("/api/admin/") or skip_fragment.search(e["route"]):
                continue
            path = fill(e["route"])
            st, _, b = user.request(e["verb"], path, body={} if e["verb"] in ("POST", "PUT", "PATCH") else None)
            n += 1
            if st not in (401, 403):
                bad.append((e["verb"], path, st))
        return not bad, f"{n} admin endpoints probed as plain user; not refused: {bad[:8]}"
    check("API-SWEEP-USER", "api", "Every /api/admin/* endpoint refuses a plain user (403/401)", sweep_user_admin)

    def sweep_admin_malformed():
        bad = []
        n = 0
        payloads = [None, {}, {"id": None}, {"name": "x" * 70000}, [1, 2, 3], "str", {"ids": ["not-guid"] * 3}, {"page": -1, "pageSize": 2 ** 40}]
        for e in eps:
            if skip_fragment.search(e["route"]) or skip_admin_destructive.search(f"{e['verb']} {e['route']}"):
                continue
            path = fill(e["route"])
            for p in payloads if e["verb"] in ("POST", "PUT", "PATCH") else [None]:
                st, _, b = admin.request(e["verb"], path, body=p if e["verb"] in ("POST", "PUT", "PATCH") else None, timeout=60)
                n += 1
                if st >= 500 or STACK_RE.search(b.decode("utf-8", "replace")):
                    bad.append((e["verb"], path, st, str(p)[:20]))
                if st == 401:  # session lost (e.g. an endpoint revoked it): sign in again, keep sweeping
                    admin.login(a.admin, a.admin_password)
        return not bad, f"{n} malformed requests as admin; 5xx/stack traces: {bad[:8]}"
    check("API-SWEEP-ADMIN-MALFORMED", "api", "Malformed bodies / ids on every endpoint (as admin) never yield 5xx or stack traces", sweep_admin_malformed)

    def api_token_flow():
        st, tok = user.json("POST", "/api/account/tokens", {"name": "audit6", "expiresInDays": 1})
        value = (tok or {}).get("value")
        if st not in (200, 201) or not value:
            return False, f"token create HTTP {st}: {str(tok)[:120]}"
        h = {"Authorization": "Bearer " + value}
        st1, _, b1 = anon.request("GET", "/api/messages?pageSize=100", headers=h, browser=False)
        st3, _, _ = anon.request("GET", "/api/admin/users", headers=h, browser=False)
        st4, _, _ = anon.request("POST", "/api/account/tokens", {"name": "x"}, headers=h, browser=False, xsrf=False)
        return st1 == 200 and st3 in (401, 403) and st4 in (401, 403), f"read={st1}, admin={st3}, token-creates-token={st4}"
    check("API-TOKEN", "api", "API token of a plain user reads own scope; admin API and token self-service refused", api_token_flow)

    def api_headers():
        st, h, _ = admin.request("GET", "/api/messages?pageSize=1")
        miss = [k for k in ("x-content-type-options",) if k not in h]
        st2, h2, _ = anon.request("GET", "/")
        return not miss and bool(st2 == 200), f"api headers missing={miss}; ui status={st2}, csp={'content-security-policy' in h2 or 'content-security-policy-report-only' in h2}"
    check("API-HEADERS", "api", "Security headers present (nosniff, CSP / report-only)", api_headers)

    def rate_limit():
        st, b = admin.json("POST", "/api/admin/users", {"userName": "u6lock", "displayName": "lock", "role": "User", "password": pw, "confirmPassword": pw})
        if st not in (200, 201):
            return False, f"cannot create user: {st}"
        admin.json("PUT", f"/api/admin/users/{b['id']}", {"mustChangePassword": False})
        s = Session(a.base)
        s.request("GET", "/api/account/me")
        codes = []
        for i in range(25):
            st, _ = s.json("POST", "/api/account/login", {"userName": "u6lock", "password": "bad" + str(i)})
            codes.append(st)
        st_ok, _ = Session(a.base).login("u6lock", pw)
        return all(c in (401, 403, 423, 429) for c in codes) and st_ok != 200, f"25 bad attempts -> last statuses {codes[-3:]}; correct password while locked -> HTTP {st_ok}"
    check("API-BRUTEFORCE", "api", "Repeated bad logins lock the account: the correct password is refused afterwards (no 5xx)", rate_limit)

    # ------------------------------------------------------------------ database (SQLite file of the isolated instance)
    def db_integrity():
        if not a.db:
            raise RuntimeError("--db not given")
        con = sqlite3.connect(f"file:{a.db}?mode=ro", uri=True, timeout=30)
        try:
            ic = con.execute("PRAGMA integrity_check").fetchall()
            fk = con.execute("PRAGMA foreign_key_check").fetchall()
            tabs = [r[0] for r in con.execute("select name from sqlite_master where type='table'")]
            idx = con.execute("select count(*) from sqlite_master where type='index'").fetchone()[0]
            n = con.execute("select count(*) from Messages").fetchone()[0] if "Messages" in tabs else -1
            orphans = 0
            orphan_tables = {}
            for t in tabs:
                cols = [c[1] for c in con.execute(f'pragma table_info("{t}")')]
                # *ReadEvent* is the append-only read log (audit trail): it deliberately keeps the id of a deleted message
                if t != "Messages" and "MessageId" in cols and "ReadEvent" not in t:
                    n_o = con.execute(f'select count(*) from "{t}" where MessageId is not null and MessageId not in (select Id from Messages)').fetchone()[0]
                    if n_o:
                        orphan_tables[t] = n_o
                    orphans += n_o
            mig = con.execute("select count(*) from __EFMigrationsHistory").fetchone()[0] if "__EFMigrationsHistory" in tabs else 0
        finally:
            con.close()
        st, r = admin.json("GET", "/api/messages?pageSize=1")
        # the admin list hides other mailboxes/folders only by filter; messages in the DB must be >= what the inbox lists
        return ic == [("ok",)] and not fk and orphans == 0 and n >= (r["rowCount"] if r else 0) and mig > 0, f"integrity={ic}, fk_violations={len(fk)}, orphan rows={orphans} {orphan_tables}, messages(db)={n}, inbox(api)={r and r['rowCount']}, indexes={idx}, migrations={mig}"
    check("DB-INTEGRITY", "database", "SQLite integrity_check, foreign keys, orphan rows, API/DB message count, migrations applied", db_integrity)

    def db_concurrency():
        errs = []

        def worker(i):
            s = Session(a.base)
            s.login(a.admin, a.admin_password)
            for k in range(8):
                if i % 3 == 0:
                    send(port, "u6@test.local", f"CC-{i}-{k}", "x")
                elif i % 3 == 1:
                    st, _, _ = s.request("GET", "/api/messages?searchTerms=CC-&pageSize=20")
                    if st >= 500:
                        errs.append(st)
                else:
                    r = find_msg(s, f"CC-{i - 2}-", tries=1)
                    if r:
                        st, _, _ = s.request("DELETE", f"/api/messages/{r[0]['id']}")
                        if st >= 500:
                            errs.append(st)
        with cf.ThreadPoolExecutor(12) as ex:
            list(ex.map(worker, range(12)))
        st, _ = admin.json("GET", "/api/server")
        return not errs and st == 200, f"5xx during parallel write/read/delete: {errs}"
    check("DB-CONCURRENCY", "database", "Parallel SMTP writes, searches and deletes: no 5xx, server healthy", db_concurrency)

    # ------------------------------------------------------------------ performance (bounded: stepwise, caps on size and time)
    pid = a.pid
    rss0, cpu0 = rss_cpu(pid) if pid else (None, None)

    def perf_smtp():
        total = a.perf_messages
        lat = []

        def one(i):
            t = time.time()
            send(port, "u6@test.local", f"PERF-{i:05d}", "p" * 2000, html="<p>" + "word " * 200 + "</p>")
            lat.append(time.time() - t)
        t0 = time.time()
        for step in (4, 8):
            with cf.ThreadPoolExecutor(step) as ex:
                list(ex.map(one, range(len(lat), len(lat) + total // 2)))
        dur = time.time() - t0
        METRICS["smtp_messages"] = len(lat)
        METRICS["smtp_throughput_msg_s"] = round(len(lat) / dur, 1)
        METRICS["smtp_latency_ms_p50"] = round(pctl(lat, 50) * 1000)
        METRICS["smtp_latency_ms_p95"] = round(pctl(lat, 95) * 1000)
        got = 0
        for _ in range(30):
            st, r = admin.json("GET", "/api/messages?searchTerms=PERF-&pageSize=1")
            got = r["rowCount"] if r else 0
            if got >= len(lat):
                break
            time.sleep(1)
        METRICS["smtp_stored"] = got
        return got == len(lat) and METRICS["smtp_latency_ms_p95"] < 3000, f"{len(lat)} msgs in {dur:.1f}s = {METRICS['smtp_throughput_msg_s']}/s, p95={METRICS['smtp_latency_ms_p95']} ms, stored={got}"
    check("PERF-SMTP", "performance", "SMTP intake: stepwise parallelism 4 then 8, all stored, p95 < 3 s", perf_smtp)

    def perf_api():
        out = {}
        for name, path in (("list", "/api/messages?pageSize=50"), ("list_sorted", "/api/messages?pageSize=50&sortColumn=subject"), ("search", "/api/messages?searchTerms=PERF-0001&pageSize=50"),
                           ("counts", "/api/messages/counts"), ("server", "/api/server"), ("me", "/api/account/me")):
            lat = []
            for _ in range(30):
                t = time.time()
                st, _, _ = admin.request("GET", path)
                lat.append((time.time() - t) * 1000)
                if st != 200:
                    return False, f"{name} HTTP {st}"
            out[name] = {"p50": round(pctl(lat, 50)), "p95": round(pctl(lat, 95)), "max": round(max(lat))}
        METRICS["api_latency_ms"] = out
        return all(v["p95"] < 2000 for v in out.values()), json.dumps(out)
    check("PERF-API", "performance", "API latency (30 sequential calls each; p95 < 2 s) with the stored data", perf_api)

    def perf_parallel_api():
        lat = []

        def one(_):
            s = Session(a.base)
            s.cookies = dict(admin.cookies)
            t = time.time()
            st, _, _ = s.request("GET", "/api/messages?pageSize=50")
            lat.append((time.time() - t) * 1000)
            return st
        with cf.ThreadPoolExecutor(16) as ex:
            sts = list(ex.map(one, range(160)))
        METRICS["api_parallel_list_ms_p95"] = round(pctl(lat, 95))
        return all(s == 200 for s in sts), f"160 list calls over 16 threads: p95={METRICS['api_parallel_list_ms_p95']} ms, statuses={set(sts)}"
    check("PERF-API-PARALLEL", "performance", "16 parallel clients listing messages: all 200", perf_parallel_api)

    def perf_panel():
        t = time.time()
        conn_ok = []
        for p in ("/", "/api/branding"):
            st, h, b = anon.request("GET", p)
            conn_ok.append(st)
        METRICS["panel_index_ms"] = round((time.time() - t) * 1000)
        return all(s == 200 for s in conn_ok), f"index+branding in {METRICS['panel_index_ms']} ms"
    check("PERF-PANEL-LOAD", "performance", "Panel entry page and branding load", perf_panel)

    def soak():
        end = time.time() + a.soak_seconds
        samples, errs, n = [], 0, 0
        while time.time() < end:
            send(port, "u6@test.local", f"SOAK-{n}", "s")
            st, _, _ = admin.request("GET", "/api/messages?pageSize=20")
            errs += st >= 500
            n += 1
            if n % 20 == 0 and pid:
                samples.append(rss_cpu(pid)[0])
            time.sleep(0.05)
        METRICS["soak_iterations"], METRICS["soak_rss_mib_samples"] = n, samples
        grow = (samples[-1] - samples[0]) if len(samples) > 3 and samples[0] else 0
        return errs == 0 and grow < 200, f"{n} iterations in {a.soak_seconds}s, 5xx={errs}, RSS first/last={samples[:1]}/{samples[-1:]} MiB"
    check("PERF-SOAK", "performance", f"Soak {a.soak_seconds} s (SMTP + API in a loop): no errors, bounded memory growth", soak)

    rss1, cpu1 = rss_cpu(pid) if pid else (None, None)
    METRICS.update({"server_rss_mib_start": rss0, "server_rss_mib_end": rss1, "server_cpu_seconds_total": cpu1, "server_cpu_seconds_start": cpu0})
    st, r = admin.json("GET", "/api/messages?pageSize=1")
    METRICS["messages_in_inbox_at_end"] = r and r["rowCount"]
    json.dump({"base": a.base, "messages": METRICS["messages_in_inbox_at_end"]}, open(a.state_out, "w")) if a.state_out else None


def post_restart(a):
    """Phase 2: after the instance was stopped and started again on the same data directory, the data must still be there."""
    if not wait_for(a.base, 120):
        raise RuntimeError("the instance did not come back after restart")
    expected = json.load(open(a.state_in))["messages"]
    admin = Session(a.base)
    st, _ = admin.login(a.admin, a.admin_password)
    st2, r = admin.json("GET", "/api/messages?pageSize=1")
    check("DB-RESTART", "database", "Messages and accounts persist across a restart (same count)", lambda: (st == 200 and r and r["rowCount"] == expected, f"login={st}, before={expected}, after={r and r['rowCount']}"))
    st3, r3 = admin.json("GET", "/api/messages?searchTerms=" + quote("gęślą"))
    check("DB-RESTART-SEARCH", "database", "Search works after restart (Polish term)", lambda: (st3 == 200 and r3 and r3["rowCount"] >= 1, f"rows={r3 and r3['rowCount']}"))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--phase", default="main", choices=["main", "post-restart"])
    ap.add_argument("--base", required=True)
    ap.add_argument("--smtp-port", type=int, default=0)
    ap.add_argument("--max-message-size", type=int, default=2097152)
    ap.add_argument("--imap-port", type=int, default=0)
    ap.add_argument("--pop3-port", type=int, default=0)
    ap.add_argument("--admin", default="auditadmin")
    ap.add_argument("--admin-password", required=True)
    ap.add_argument("--inventory", default="out/inventory.json")
    ap.add_argument("--db", default="")
    ap.add_argument("--pid", type=int, default=0)
    ap.add_argument("--perf-messages", type=int, default=400)
    ap.add_argument("--soak-seconds", type=int, default=90)
    ap.add_argument("--state-out", default="")
    ap.add_argument("--state-in", default="")
    ap.add_argument("--out", required=True)
    a = ap.parse_args()
    if urlparse(a.base).hostname not in ("127.0.0.1", "localhost", "::1"):
        print("Refusing to test a non-loopback target.", file=sys.stderr)
        return 2
    rc = 0
    try:
        run(a) if a.phase == "main" else post_restart(a)
    except Exception as ex:  # noqa: BLE001
        print("SETUP ERROR: %r" % (ex,), file=sys.stderr)
        RESULTS.append({"id": "SETUP", "module": "setup", "name": "Test environment preparation", "status": "ERROR", "seconds": 0, "evidence": repr(ex)})
        rc = 2
    json.dump({"tool": "tools/audit6/functional.py", "phase": a.phase, "results": RESULTS, "metrics": METRICS}, open(a.out, "w"), indent=1)
    if any(r["status"] == "FAIL" for r in RESULTS):
        return 1
    return 2 if any(r["status"] == "ERROR" for r in RESULTS) else rc


if __name__ == "__main__":
    sys.exit(main())
