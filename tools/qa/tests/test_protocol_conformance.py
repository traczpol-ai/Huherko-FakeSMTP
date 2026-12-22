"""Protocol conformance (stage 10, section 4): SMTP (RFC 5321, 1870, 3030, 2920, 6152) and MIME (RFC 2045-2049, 2231, 5322).

Each test names the RFC requirement it checks. The client is a raw socket, so nothing hides what the server sent.
A deviation that is intended is listed in the test with the reason; nothing is skipped silently.
"""
import re
import socket
import time

import pytest

pytestmark = pytest.mark.layer("conformance")


class Raw:
    def __init__(self, srv, timeout=10):
        self.s = socket.create_connection(("127.0.0.1", srv.smtp_port), timeout=timeout)
        self.f = self.s.makefile("rb")
        self.greeting = self.reply()

    def reply(self):
        lines = []
        while True:
            l = self.f.readline().decode("utf-8", "replace").rstrip("\r\n")
            assert l, "connection closed while waiting for a reply"
            lines.append(l)
            if len(l) < 4 or l[3] != "-":
                return lines

    def cmd(self, line, raw=False):
        self.s.sendall(line if raw else line.encode() + b"\r\n")
        return self.reply()

    def code(self, line):
        return int(self.cmd(line)[-1][:3])

    def close(self):
        try:
            self.s.close()
        except OSError:
            pass


@pytest.fixture()
def c(srv):
    r = Raw(srv)
    yield r
    r.close()


@pytest.mark.covers("RFC5321.greeting")
def test_greeting_is_220_with_domain(c):
    """RFC 5321 4.2.2 / 4.3.1: the connection opens with a 220 reply that carries the server's domain."""
    assert len(c.greeting) >= 1 and re.match(r"220[ -]\S+", c.greeting[0]), c.greeting


@pytest.mark.covers("RFC5321.ehlo")
def test_ehlo_is_multiline_and_advertises_extensions(c):
    """RFC 5321 4.1.1.1 / RFC 1869: EHLO answers 250 lines ('250-' continuation, last '250 '); SIZE (1870) and
    8BITMIME (6152) are advertised because the server enforces them."""
    r = c.cmd("EHLO client.test")
    assert all(l.startswith("250") for l in r) and r[-1].startswith("250 ") and all(l[3] == "-" for l in r[:-1])
    ext = {l[4:].split(" ")[0].upper() for l in r[1:]}
    assert {"SIZE", "8BITMIME"} <= ext, ext


@pytest.mark.covers("RFC5321.helo")
def test_helo_is_accepted(c):
    assert c.code("HELO client.test") == 250


@pytest.mark.covers("RFC5321.verbs_case")
def test_verbs_are_case_insensitive(c):
    """RFC 5321 2.4: command verbs are case-insensitive."""
    assert c.code("ehlo client.test") == 250
    assert c.code("mail from:<a@a.test>") == 250
    assert c.code("rcpt to:<b@b.test>") == 250
    assert c.code("rSeT") == 250


@pytest.mark.covers("RFC5321.sequence")
def test_command_sequence_errors_are_503(c):
    """RFC 5321 4.1.4: RCPT before MAIL and DATA before RCPT are 503 (bad sequence)."""
    c.cmd("EHLO client.test")
    assert c.code("RCPT TO:<b@b.test>") == 503
    assert c.code("DATA") in (503, 554)
    c.cmd("MAIL FROM:<a@a.test>")
    assert c.code("DATA") in (503, 554)          # no valid recipients
    assert c.code("MAIL FROM:<a@a.test>") == 503  # nested MAIL


@pytest.mark.covers("RFC5321.syntax_errors")
@pytest.mark.parametrize("line,codes", [
    ("FROBNICATE", (500, 502)),                  # unrecognised command
    ("MAIL FROM a@a.test", (501,)),              # syntax error in parameters
    ("MAIL FROM:<a@a.test> BODY=XYZ", (501, 555)),
    ("RCPT TO:b@b.test", (501,)),
], ids=["unknown", "no-colon", "bad-body", "no-brackets"])
def test_syntax_errors_get_5xx_replies_and_the_session_survives(c, line, codes):
    """RFC 5321 4.2.2: 500 unknown command, 501 syntax error; the session stays usable afterwards."""
    c.cmd("EHLO client.test")
    if line.startswith("RCPT"):
        c.cmd("MAIL FROM:<a@a.test>")
    assert c.code(line) in codes
    assert c.code("NOOP") == 250


@pytest.mark.covers("RFC5321.rset_noop_quit")
def test_rset_clears_the_transaction_noop_and_quit(c):
    """RFC 5321 4.1.1.5, 4.1.1.9, 4.1.1.10."""
    c.cmd("EHLO client.test")
    assert c.code("MAIL FROM:<a@a.test>") == 250 and c.code("RCPT TO:<b@b.test>") == 250
    assert c.code("RSET") == 250
    assert c.code("RCPT TO:<b@b.test>") == 503            # transaction was cleared
    assert c.code("NOOP") == 250
    assert c.code("QUIT") == 221
    assert c.f.readline() == b"", "server must close the connection after 221"


@pytest.mark.covers("RFC5321.vrfy")
def test_vrfy_answers_without_leaking_users(c):
    """RFC 5321 3.5.3: VRFY may be refused (252/502/550) but must not be a 5xx crash or a user oracle (never 250 with a mailbox)."""
    c.cmd("EHLO client.test")
    r = c.cmd("VRFY admin")
    assert r[-1][:3] in ("252", "502", "550", "500", "504"), r


@pytest.mark.covers("RFC5321.null_sender")
def test_null_reverse_path_is_accepted(c):
    """RFC 5321 4.5.5: MAIL FROM:<> (bounces) must be accepted."""
    c.cmd("EHLO client.test")
    assert c.code("MAIL FROM:<>") == 250


@pytest.mark.covers("RFC1870.size")
def test_size_extension(srv, c):
    """RFC 1870: SIZE=n is accepted when it fits and refused with 552 when it exceeds the advertised maximum."""
    ehlo = c.cmd("EHLO client.test")
    size_line = next((l for l in ehlo if l[4:].upper().startswith("SIZE")), "")
    limit = int(size_line.split()[-1]) if size_line.split()[-1].isdigit() else 0
    assert c.code("MAIL FROM:<a@a.test> SIZE=1000") == 250
    c.cmd("RSET")
    if limit:
        assert c.code(f"MAIL FROM:<a@a.test> SIZE={limit + 1}") == 552
    else:
        pytest.skip("INCOMPLETE: server advertises SIZE without a limit, over-limit rejection not testable")


@pytest.mark.covers("RFC6152.8bitmime")
def test_8bitmime_parameter_is_accepted(c):
    c.cmd("EHLO client.test")
    assert c.code("MAIL FROM:<a@a.test> BODY=8BITMIME") == 250


def send_data(c, payload: bytes):
    assert c.code("MAIL FROM:<conf@a.test>") == 250
    assert c.code("RCPT TO:<conf@b.test>") == 250
    assert c.code("DATA") == 354
    return c.cmd(payload + b"\r\n.\r\n", raw=True)


def stored_by_subject(admin, subject, timeout=15):
    deadline = time.time() + timeout
    while time.time() < deadline:
        page = admin.messages(searchTerms=subject)
        if page["rowCount"]:
            return page["results"][0]
        time.sleep(0.2)
    return None


@pytest.mark.covers("RFC5321.dot_stuffing")
def test_dot_stuffing_is_removed(srv, admin, c):
    """RFC 5321 4.5.2: a leading '.' sent as '..' is delivered as a single '.'; a lone '.' line ends the data."""
    c.cmd("EHLO client.test")
    r = send_data(c, b"Subject: dot-stuffing-conf\r\nFrom: conf@a.test\r\nTo: conf@b.test\r\n\r\n..leading dot\r\n...two dots\r\nend")
    assert r[-1].startswith("250"), r
    m = stored_by_subject(admin, "dot-stuffing-conf")
    assert m, "accepted message was not stored"
    body = admin.get(f"/api/Messages/{m['id']}/plaintext").text.replace("\r\n", "\n")
    assert ".leading dot\n..two dots\nend" in body, repr(body)


@pytest.mark.covers("RFC5321.line_length")
def test_998_character_line_is_accepted_and_kept(srv, admin, c):
    """RFC 5322 2.1.1: lines up to 998 characters (plus CRLF) must be accepted and delivered unchanged."""
    c.cmd("EHLO client.test")
    line = "x" * 998
    r = send_data(c, b"Subject: line998-conf\r\nFrom: conf@a.test\r\nTo: conf@b.test\r\n\r\n" + line.encode())
    assert r[-1].startswith("250"), r
    m = stored_by_subject(admin, "line998-conf")
    assert m and line in admin.get(f"/api/Messages/{m['id']}/plaintext").text


@pytest.mark.covers("RFC5321.command_line_length")
def test_overlong_command_line_is_refused_not_crashed(srv, c):
    """RFC 5321 4.5.3.1.4: command lines over 512 octets may be refused (500/501/554); the server must survive."""
    c.cmd("EHLO client.test")
    r = c.cmd("NOOP " + "a" * 5000)
    assert r[-1][0] in "245", r      # refused or ignored, never a hang or crash
    s2 = Raw(srv)
    assert s2.greeting[0].startswith("220")
    s2.close()


@pytest.mark.covers("RFC5321.no_data_loss_on_pipelining")
def test_pipelined_commands_get_ordered_replies(c):
    """RFC 2920: commands sent without waiting are answered in order."""
    c.cmd("EHLO client.test")
    c.s.sendall(b"MAIL FROM:<a@a.test>\r\nRCPT TO:<b@b.test>\r\nRSET\r\nNOOP\r\n")
    codes = [c.reply()[-1][:3] for _ in range(4)]
    assert codes == ["250", "250", "250", "250"], codes


@pytest.mark.covers("RFC5321.quit_without_message")
def test_abrupt_disconnect_leaves_no_message(srv, admin):
    """RFC 5321 6.1: a transaction that was not completed with '.' leaves nothing behind."""
    c = Raw(srv)
    c.cmd("EHLO client.test")
    c.cmd("MAIL FROM:<a@a.test>"); c.cmd("RCPT TO:<b@b.test>"); c.cmd("DATA")
    c.s.sendall(b"Subject: abort-conf\r\n\r\nhalf a message")
    c.close()
    time.sleep(1.0)
    assert admin.messages(searchTerms="abort-conf")["rowCount"] == 0


# ---------------------------------------------------------------------------------------------------------------------
# MIME / message format conformance: wire bytes written out by hand, expected values from the RFC examples
def deliver(srv, admin, raw: bytes, tag: str):
    with srv.smtp() as s:
        s.sendmail("conf@a.test", ["conf@b.test"], raw)
    m = stored_by_subject(admin, tag)
    assert m, f"{tag}: accepted but not stored"
    return m, admin.get(f"/api/Messages/{m['id']}").json()


@pytest.mark.covers("RFC2047.encoded_words")
@pytest.mark.parametrize("hdr,expected", [
    ("=?UTF-8?B?enXFvMOzxYLEhw==?=", "zużółć"),                      # RFC 2047 B encoding
    ("=?ISO-8859-2?Q?za=BF=F3=B3=E6?=", "zażółć"),                  # Q encoding, Latin-2
    ("=?utf-8?q?a_b?= =?utf-8?q?c?=", "a bc"),                      # 2047 6.2: whitespace between adjacent encoded-words is ignored
    ("=?US-ASCII?Q?Keith_Moore?=", "Keith Moore"),
], ids=["B", "Q-latin2", "adjacent", "ascii"])
def test_rfc2047_encoded_word_subjects(srv, admin, hdr, expected):
    tag = "ew" + str(abs(hash(hdr)) % 10**7)
    raw = f"From: conf@a.test\r\nTo: conf@b.test\r\nX-Tag: {tag}\r\nSubject: {hdr}\r\n\r\nbody {tag}\r\n".encode()
    deadline = time.time() + 15
    with srv.smtp() as s:
        s.sendmail("conf@a.test", ["conf@b.test"], raw)
    while time.time() < deadline:
        page = admin.messages(searchTerms=tag)
        if page["rowCount"]:
            assert page["results"][0]["subject"] == expected
            return
        time.sleep(0.2)
    pytest.fail("not stored")


@pytest.mark.covers("RFC2231.filename")
def test_rfc2231_and_rfc2047_attachment_names(srv, admin):
    """RFC 2231 section 4 (filename*=charset''percent-encoded) and RFC 2047 names are decoded."""
    tag = "rfc2231conf"
    raw = (f"From: conf@a.test\r\nTo: conf@b.test\r\nSubject: {tag}\r\nMIME-Version: 1.0\r\n"
           "Content-Type: multipart/mixed; boundary=BB\r\n\r\n--BB\r\nContent-Type: text/plain\r\n\r\nhello\r\n"
           "--BB\r\nContent-Type: application/octet-stream\r\n"
           "Content-Disposition: attachment; filename*=UTF-8''za%C5%BC%C3%B3%C5%82%C4%87.txt\r\nContent-Transfer-Encoding: base64\r\n\r\nQUJD\r\n"
           "--BB\r\nContent-Type: application/octet-stream; name=\"=?UTF-8?B?enXFvMOzxYLEhy5iaW4=?=\"\r\n"
           "Content-Disposition: attachment\r\nContent-Transfer-Encoding: base64\r\n\r\nREVG\r\n--BB--\r\n").encode()
    m, d = deliver(srv, admin, raw, tag)
    names = sorted(a["fileName"] for a in admin.get(f"/api/Messages/{m['id']}/attachments").json())
    assert names == ["zażółć.txt", "zużółć.bin"], names


@pytest.mark.covers("RFC2045.transfer_encodings")
def test_base64_and_quoted_printable_bodies_are_decoded(srv, admin):
    """RFC 2045 6.7 (quoted-printable with soft line breaks) and 6.8 (base64 with line breaks)."""
    tag = "rfc2045conf"
    qp = "Zażółć=\r\n gęślą jaźń =C5=BC"
    raw = (f"From: conf@a.test\r\nTo: conf@b.test\r\nSubject: {tag}\r\nMIME-Version: 1.0\r\n"
           "Content-Type: multipart/alternative; boundary=\"b/1\"\r\n\r\npreamble ignored\r\n--b/1\r\n"
           "Content-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n"
           + __import__("base64").encodebytes("Zażółć gęślą jaźń".encode()).decode().replace("\n", "\r\n") +
           "--b/1\r\nContent-Type: text/html; charset=utf-8\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\n"
           "<p>Za=C5=BC=C3=B3=C5=82=C4=87 =\r\ng=C4=99=C5=9Bl=C4=85</p>\r\n--b/1--\r\nepilogue ignored\r\n").encode()
    m, d = deliver(srv, admin, raw, tag)
    assert admin.get(f"/api/Messages/{m['id']}/plaintext").text.strip() == "Zażółć gęślą jaźń"
    html = admin.get(f"/api/Messages/{m['id']}/html").text
    assert "Zażółć gęślą" in html, html


@pytest.mark.covers("RFC5322.address_syntax")
def test_rfc5322_address_forms_in_headers(srv, admin):
    """RFC 5322 3.4: display names with quotes/comments, folded headers, group syntax. The list shows the address."""
    tag = "rfc5322conf"
    raw = (f"From: \"Doe, John\" (comment) <john@a.test>\r\nTo: Group: <g1@b.test>,\r\n  g2@b.test;\r\n"
           f"Subject: {tag} folded\r\n header continues\r\nDate: Fri, 21 Nov 1997 09:55:06 -0600\r\n\r\nbody\r\n").encode()
    m, d = deliver(srv, admin, raw, tag)
    assert m["subject"] == f"{tag} folded header continues"
    assert d["from"] and "john@a.test" in d["from"]


@pytest.mark.covers("RFC5321.no_data_loss_on_pipelining")
def test_a_long_pipeline_with_whole_messages_in_one_write_loses_nothing(srv, admin):
    """RFC 2920 at its limits: 500 commands and then 20 complete transactions, message data included, without waiting."""
    import threading
    import uuid
    tag = "pipe-" + uuid.uuid4().hex[:8]
    r = Raw(srv, timeout=60)
    try:
        r.cmd("EHLO client.test")
        one = "MAIL FROM:<a@a.test>\r\nRCPT TO:<b@b.test>\r\nDATA\r\nSubject: {}\r\n\r\nNOOP\r\n..\r\n.\r\n"
        data = b"NOOP\r\n" * 500 + "".join(one.format(f"{tag}-{i:02d}") for i in range(20)).encode() + b"NOOP\r\n"
        writer = threading.Thread(target=r.s.sendall, args=(data,))   # the replies are read while the rest is still being sent
        writer.start()
        assert {r.reply()[-1][:3] for _ in range(500)} == {"250"}
        assert [[r.reply()[-1][:3] for _ in range(4)] for _ in range(20)] == [["250", "250", "354", "250"]] * 20
        assert r.reply()[-1][:3] == "250"
        writer.join()
    finally:
        r.close()
    page = admin.messages(searchTerms=tag, pageSize=100)
    assert sorted(m["subject"] for m in page["results"]) == [f"{tag}-{i:02d}" for i in range(20)]
