"""Protocol edges (stage 11): the refusals and the limits next to test_protocol_conformance.py, over a raw socket."""
import imaplib
import poplib
import time
import uuid

import pytest

from test_configuration_observability import no_verify
from test_protocol_conformance import Raw

pytestmark = pytest.mark.layer("conformance")


@pytest.fixture()
def c(srv):
    r = Raw(srv)
    yield r
    r.close()


def start_data(c, to="edge@host.test"):
    assert c.code("EHLO client.test") == 250
    assert c.code("MAIL FROM:<a@example.com>") == 250
    assert c.code(f"RCPT TO:<{to}>") == 250
    assert c.code("DATA") == 354


@pytest.mark.covers("RFC5321.end_of_data", "SMTP.receive")
@pytest.mark.parametrize("name,ending", [("LF.LF", b"\n.\n"), ("LF.CRLF", b"\n.\r\n"), ("CRLF.LF", b"\r\n.\n"), ("CR.CR", b"\r.\r"),
                                         ("CRLF-CR.CRLF", b"\r\n\r.\r\n"), ("CRLF.CRCRLF", b"\r\n.\r\r\n"), ("CR.CRLF", b"\r.\r\n")])
def test_other_line_ends_around_the_dot_are_refused_as_end_of_data(srv, admin, c, name, ending):
    """S11-018 (RFC 5321 2.3.8, 4.1.1.4): a relay passes a message on with such a sequence inside; if it ended the message here, the rest
    would run as commands and store a second message with any sender (SMTP smuggling)."""
    tag = uuid.uuid4().hex[:10]
    start_data(c)
    c.s.sendall(f"Subject: outer-{tag}\r\n\r\nbody".encode() + ending
                + f"MAIL FROM:<forged@example.org>\r\nRCPT TO:<edge@host.test>\r\nDATA\r\nSubject: forged-{tag}\r\n\r\nx\r\n.\r\n".encode())
    assert c.reply()[-1].startswith("250"), name
    assert c.code("NOOP") == 250   # nothing of the message was taken for a command, so this is the answer to NOOP
    assert "did nothing" in c.cmd("NOOP")[-1]
    subjects = [m["subject"] for m in admin.messages(pageSize=100, searchTerms=tag)["results"]]
    assert subjects == [f"outer-{tag}"], (name, subjects)


@pytest.mark.covers("RFC5321.end_of_data")
def test_a_client_that_uses_bare_line_feeds_everywhere_still_works(srv, admin, c):
    """Kept on purpose for scripts and telnet: the DATA command itself ends with a bare LF."""
    tag = uuid.uuid4().hex[:10]
    for line in (b"EHLO x\n", b"MAIL FROM:<a@example.com>\n", b"RCPT TO:<edge@host.test>\n", b"DATA\n"):
        assert c.cmd(line, raw=True)[-1][0] in "23"
    assert c.cmd(f"Subject: lf-{tag}\n\nbody\n.\n".encode(), raw=True)[-1].startswith("250")
    assert admin.messages(searchTerms=tag)["rowCount"] == 1


@pytest.mark.covers("RFC5321.end_of_data", "SMTP.eml_roundtrip")
def test_a_carriage_return_inside_a_line_is_stored_as_sent(srv, admin, c):
    tag = uuid.uuid4().hex[:10]
    start_data(c)
    assert c.cmd(f"Subject: cr-{tag}\r\n\r\none\rtwo\r\n.\r\n".encode(), raw=True)[-1].startswith("250")
    row = admin.messages(searchTerms=tag)["results"][0]
    assert b"one\rtwo" in admin.get(f"/api/Messages/{row['id']}/download").content


@pytest.mark.covers("RFC5321.greeting", "RFC5321.no_data_loss_on_pipelining")
def test_commands_sent_before_the_greeting_are_answered_in_order(srv):
    r = Raw(srv)
    try:
        r.s.sendall(b"EHLO x\r\nBOGUS\r\nMAIL FROM:<a@example.com>\r\nRCPT TO:<b@host.test>\r\nRSET\r\nDATA\r\nNOOP\r\n")   # all in one packet
        assert [r.reply()[-1][:3] for _ in range(7)] == ["250", "500", "250", "250", "250", "503", "250"]
    finally:
        r.close()


@pytest.mark.covers("RFC5321.greeting", "RFC5321.quit_without_message")
def test_connections_without_a_command_or_a_goodbye_leave_the_server_working(srv, admin):
    before = admin.messages()["rowCount"]
    for limit in range(30):
        Raw(srv).close()
    r = Raw(srv)
    assert r.code("QUIT") == 221
    assert r.f.read(1) == b"", "the server closes the connection after 221"
    assert admin.messages()["rowCount"] == before


@pytest.mark.covers("RFC5321.ehlo", "RFC5321.helo", "RFC5321.verbs_case")
@pytest.mark.parametrize("line,code", [("EHLO", 250), ("HELO", 250), ("EHLO " + "a" * 5000, 250), ("hElO x", 250), ("EHLOX x", 500), ("HEL", 500), ("ehl\u00f6 x", 500)],
                         ids=["ehlo-empty", "helo-empty", "ehlo-long", "helo-mixed-case", "ehlox-unknown", "hel-unknown", "unicode-unknown"])
def test_greeting_commands_at_their_limits(c, line, code):
    """The name of the client is not checked (test tool); an unknown verb is refused and the session goes on."""
    assert c.code(line) == code
    assert c.code("NOOP") == 250


@pytest.mark.covers("RFC5321.sequence", "RFC5321.rset_noop_quit", "RFC5321.null_sender", "RFC6152.8bitmime", "RFC5322.address_syntax")
def test_refused_mail_commands_do_not_start_a_transaction(c):
    assert c.code("EHLO x") == 250
    for bad in ("MAIL FROM:<", "MAIL FROM:", "MAIL FROM:<a@example.com> BODY=BOGUS", "MAIL FROM:<a@example.com> UNKNOWN=1", "MAIL FROM:<> SIZE=-1"):
        assert c.code(bad) == 501, bad
        assert c.code("RCPT TO:<b@host.test>") == 503, "no transaction may be open after: " + bad
    assert c.code("MAIL FROM:<>") == 250
    assert c.code("MAIL FROM:<second@example.com>") == 503   # repeated MAIL
    assert c.code("RCPT TO:<>") == 501 and c.code("RCPT TO:b@host.test") == 501
    assert c.code("DATA") == 503
    for _ in range(100):   # repeated many times: no limit applies to valid commands
        assert c.code("RSET") == 250
    assert c.code("DATA") == 503


@pytest.mark.covers("RFC5321.vrfy", "RFC5321.command_line_length")
def test_vrfy_and_expn_reveal_nothing_and_a_long_valid_command_is_accepted(c):
    assert c.code("EHLO x") == 250
    answers = {c.code(v) for v in ("VRFY", "VRFY postmaster", "VRFY " + "x" * 400, "EXPN staff")}
    assert answers <= {500, 502, 252}, answers
    # RFC 5321 4.5.3.1: 64 octets before the @ and 255 after it must work.
    long_address = "a" * 64 + "@" + ".".join(["b" * 60] * 4) + ".test"
    assert c.code(f"MAIL FROM:<{long_address}>") == 250 and c.code(f"RCPT TO:<{long_address}>") == 250


@pytest.mark.covers("RFC5321.dot_stuffing", "RFC5321.line_length", "SMTP.large_message", "SMTP.long_subject")
def test_a_line_over_the_limit_is_refused_and_not_stored(srv, admin, c):
    """The limit of one line is 64 KB; more would let one line without an end fill the memory."""
    tag = uuid.uuid4().hex[:10]
    start_data(c)
    c.s.sendall(f"Subject: long-{tag}\r\n\r\n..".encode())
    try:
        c.s.sendall(b"x" * 200_000 + b"\r\n.\r\n")
        answer = c.reply()[-1]
        assert not answer.startswith("250"), answer
    except (OSError, AssertionError) as e:
        assert "250" not in str(e)
    assert admin.messages(searchTerms=tag)["rowCount"] == 0
    assert Raw(srv).code("NOOP") == 250


@pytest.mark.covers("RFC2231.filename", "RFC2045.transfer_encodings", "SMTP.html_and_alternative", "RFC5322.address_syntax")
@pytest.mark.parametrize("name,part", [
    ("filename", "Content-Type: application/octet-stream\r\nContent-Disposition: attachment; filename*0*=bogus''%ZZ; filename*2=gap\r\n\r\nx"),
    ("base64", "Content-Type: application/octet-stream; name=a.bin\r\nContent-Transfer-Encoding: base64\r\nContent-Disposition: attachment; filename=a.bin\r\n\r\n!!!not base64=="),
    ("quoted-printable", "Content-Type: text/plain; charset=bogus-charset\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\n=ZZ=E"),
    ("unknown-encoding", "Content-Type: text/html\r\nContent-Transfer-Encoding: x-unknown\r\n\r\n<b>x"),
    ("empty", "")])
def test_malformed_mime_parts_are_stored_and_every_view_answers(srv, admin, c, name, part):
    tag = uuid.uuid4().hex[:10]
    start_data(c)
    raw = (f"From: \"broken <a@@example.com>, ,;\r\nTo: <<x>>\r\nSubject: mime-{tag}\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=B\r\n\r\n"
           f"--B\r\n{part}\r\n--B--\r\n.\r\n")
    assert c.cmd(raw.encode(), raw=True)[-1].startswith("250")
    mid = admin.messages(searchTerms=tag)["results"][0]["id"]
    for view in ("", "/raw", "/source", "/plaintext", "/html", "/download", "/attachments"):
        assert admin.get(f"/api/Messages/{mid}{view}").status_code in (200, 404), view
    for a in admin.get(f"/api/Messages/{mid}/attachments").json():
        assert admin.get(f"/api/Messages/{mid}/part/{a['partId']}/content").status_code == 200
    assert admin.delete(f"/api/Messages/{mid}").status_code in (200, 204)


@pytest.mark.covers("IMAP.bad_credentials", "POP3.bad_credentials")
@pytest.mark.parametrize("user,password", [("", ""), ("qaadmin", ""), ("x" * 1000, "y" * 1000), ("qaadmin' OR 1=1--", "x"), ("%s{0}\\", "\\\"")],
                         ids=["empty", "empty-password", "long", "sql", "format"])
def test_mail_logins_with_odd_credentials_are_refused_with_an_answer(srv, user, password):
    i = imaplib.IMAP4("127.0.0.1", srv.imap_port, timeout=20)
    i.starttls(no_verify())                                     # without TLS the password would not even be checked
    with pytest.raises(imaplib.IMAP4.error):
        i.login(user.replace("\\", "\\\\"), password)
    assert i.noop()[0] == "OK"
    i.logout()
    p = poplib.POP3("127.0.0.1", srv.pop3_port, timeout=20)
    p.stls(no_verify())
    with pytest.raises(poplib.error_proto):
        p.user(user)
        p.pass_(password)
    p.close()
    time.sleep(0.1)


@pytest.mark.covers("RFC5321.sequence", "RFC5321.greeting", "RFC5321.helo")
@pytest.mark.parametrize("greeting", ["EHLO client.test", "HELO client.test"])
def test_mail_before_the_greeting_is_503_and_works_after_it(srv, admin, c, greeting):
    """RFC 5321 4.1.4: a client issues EHLO or HELO before it starts a mail transaction."""
    tag = uuid.uuid4().hex[:10]
    assert c.code("MAIL FROM:<a@example.com>") == 503
    assert c.code("RCPT TO:<edge@host.test>") == 503
    assert c.code("DATA") == 503
    for allowed in ("NOOP", "RSET"):   # RFC 5321 4.1.4: these work without a greeting
        assert c.code(allowed) == 250
    assert c.code("MAIL FROM:<a@example.com>") == 503, "RSET is no greeting"
    assert c.code(greeting) == 250
    assert c.code("RSET") == 250
    assert c.code("MAIL FROM:<a@example.com>") == 250, "RSET does not take the greeting back"
    assert c.code("RCPT TO:<edge@host.test>") == 250 and c.code("DATA") == 354
    assert c.cmd(f"Subject: greeted-{tag}\r\n\r\nbody\r\n.\r\n".encode(), raw=True)[-1].startswith("250")
    assert admin.messages(searchTerms=tag)["rowCount"] == 1


@pytest.mark.covers("RFC5321.syntax_errors", "RFC5322.address_syntax")
@pytest.mark.parametrize("path", ["a@example.com", "<a@example.com", "a@example.com>", "<<a@example.com>>", "<a b@example.com>", "<a@@example.com>",
                                  "<@example.com>", "<a@>", "<a@example.com>x", "Name <a@example.com>", "<a@exa mple.com>", "<.a@example.com>",
                                  "<a@-example.com>", "<a@example..com>"])
def test_badly_written_addresses_are_501_and_the_session_goes_on(c, path):
    assert c.code("EHLO x") == 250
    assert c.code("MAIL FROM:" + path) == 501, path
    assert c.code("MAIL FROM:<a@example.com>") == 250, "a refused MAIL opens no transaction"
    assert c.code("RCPT TO:" + path) == 501, path
    assert c.code("RCPT TO:<b@host.test>") == 250
    assert c.code("RSET") == 250


@pytest.mark.covers("RFC5321.syntax_errors", "RFC5322.address_syntax", "RFC5321.null_sender")
@pytest.mark.parametrize("path", ["<user+tag@example.com>", "<\"john doe\"@example.com>", "<root@localhost>", "<a@[127.0.0.1]>", "<@relay.test:a@example.com>",
                                  " <a@example.com>", "<o'brien@example.com>"])
def test_correct_and_common_addresses_are_accepted(c, path):
    assert c.code("EHLO x") == 250
    assert c.code("MAIL FROM:" + path) == 250, path
    assert c.code("RCPT TO:" + path) == 250, path
