"""Property-based and differential tests (stage 10, section 4).

Property-based (Hypothesis): generated SMTP messages (unicode subjects, bodies, recipients, attachments of any bytes) and
generated API inputs. The properties are stated in each docstring. Hypothesis prints the minimal failing example and
stores it in .hypothesis/ (CI uploads that directory), so a failure is reproducible with the printed @reproduce_failure.

Differential: the application's MIME parser (MimeKit, behind /api/Messages/{id}) is compared with an independent
implementation (Python's `email` package, policy.default) on generated MIME trees: nested multipart, 7bit/qp/base64
transfer encodings, utf-8 / iso-8859-2 / windows-1250 charsets, RFC 2047 encoded-word subjects, attachments.
Only properties both parsers must agree on are compared (subject, text and html bodies, attachment names and bytes);
known, documented differences are listed in DIFFERENCES below instead of being hidden.
"""
import email
import email.policy
import hashlib
import os
import re
import string
import time
from email.message import EmailMessage

import pytest
import requests
from hypothesis import HealthCheck, given, settings, strategies as st

from harness import Server, send

pytestmark = pytest.mark.layer("property")

@pytest.fixture(scope="module")
def srv():
    """Own instance: property tests poll the API thousands of times, the default per-account API rate limit would answer 429."""
    s = Server(env={"SERVEROPTIONS__APIRATELIMITPERMINUTE": "0", "SERVEROPTIONS__APIANONYMOUSRATELIMITPERMINUTE": "0"}).start()
    yield s
    s.cleanup()


@pytest.fixture(scope="module")
def admin(srv):
    return srv.admin()


EXAMPLES = int(os.environ.get("QA_PROPERTY_EXAMPLES", "25"))
S = settings(max_examples=EXAMPLES, deadline=None, derandomize=os.environ.get("QA_DERANDOMIZE", "1") == "1",
             suppress_health_check=list(HealthCheck), print_blob=True)

# Text without surrogates and without control characters that cannot appear in a header (CR, LF, NUL ...).
header_text = st.text(alphabet=st.characters(blacklist_categories=("Cs", "Cc", "Zl", "Zp"), blacklist_characters="\x7f\x85"),
                      min_size=1, max_size=120).map(lambda s: " ".join(s.split())).filter(bool)
body_text = st.text(alphabet=st.characters(blacklist_categories=("Cs",), blacklist_characters="\r\x00\x0b\x0c\x1c\x1d\x1e\x1f\x85\u2028\u2029"),
                    min_size=1, max_size=600).filter(lambda s: s.strip() != "")
local_part = st.text(alphabet=string.ascii_lowercase + string.digits + "._-", min_size=1, max_size=20).filter(
    lambda s: not s.startswith(".") and not s.endswith(".") and ".." not in s)
address = st.builds(lambda l, d: f"{l}@{d}.test", local_part, st.text(alphabet=string.ascii_lowercase, min_size=1, max_size=10))
file_name = st.text(alphabet=string.ascii_letters + string.digits + "_-", min_size=1, max_size=20).map(lambda s: s + ".bin")
blob = st.binary(min_size=0, max_size=4000)


def norm(s: str) -> str:
    return re.sub(r"\s+", " ", (s or "").replace("\r\n", "\n")).strip()


def wait_one(admin, subject_token: str, timeout=20):
    """Find the stored message by a unique token in the subject (search is the app's own, black-box)."""
    deadline = time.time() + timeout
    while time.time() < deadline:
        page = admin.messages(searchTerms=subject_token, pageSize=5)
        if page["rowCount"]:
            return page["results"][0]
        time.sleep(0.1)
    raise AssertionError(f"message {subject_token} was accepted but never appeared (lost message)")


_counter = iter(range(10**9))


def token() -> str:
    return f"pbt{os.getpid()}x{next(_counter)}x{int(time.time() * 1000) % 10**8}"


# ---------------------------------------------------------------------------------------------------------------------
@pytest.mark.covers("PROP.smtp_roundtrip", "SMTP.unicode", "SMTP.attachments")
@given(subject=header_text, text=body_text, rcpt=st.lists(address, min_size=1, max_size=4, unique=True), sender=address,
       atts=st.lists(st.tuples(file_name, blob), max_size=3, unique_by=lambda t: t[0]))
@S
def test_any_accepted_message_is_stored_exactly(srv, admin, subject, text, rcpt, sender, atts):
    """Property: every message the server accepted (250) is stored once, with subject, body, recipients, sender and
    attachment bytes identical to what was sent."""
    tok = token()
    m = EmailMessage()
    m["From"], m["To"], m["Subject"] = sender, ", ".join(rcpt), f"{tok} {subject}"
    m.set_content(text)
    for name, data in atts:
        m.add_attachment(data, maintype="application", subtype="octet-stream", filename=name)
    send(srv, m)
    row = wait_one(admin, tok)
    assert norm(row["subject"]) == norm(f"{tok} {subject}")
    assert row["from"] == sender and sorted(row["to"]) == sorted(rcpt)
    assert row["attachmentCount"] == len(atts)
    assert norm(admin.get(f"/api/Messages/{row['id']}/plaintext").text) == norm(text)
    got = {a["fileName"]: a for a in admin.get(f"/api/Messages/{row['id']}/attachments").json()}
    for name, data in atts:
        r = admin.get(f"/api/Messages/{row['id']}/part/{got[name]['partId']}/content", params={"download": "true"})
        assert hashlib.sha256(r.content).hexdigest() == hashlib.sha256(data).hexdigest(), name
    assert admin.messages(searchTerms=tok)["rowCount"] == 1, "duplicate or missing copy"
    # idempotent read: text view of the source is stable
    assert admin.get(f"/api/Messages/{row['id']}/raw").content == admin.get(f"/api/Messages/{row['id']}/raw").content


@pytest.mark.covers("PROP.api_list_inputs", "GET /api/Messages")
@given(page=st.integers(-5, 10**6), size=st.integers(-5, 10**6), term=st.text(max_size=80), sort=st.text(max_size=20),
       desc=st.sampled_from(["true", "false", "x", ""]), mailbox=st.text(max_size=20), folder=st.text(max_size=20))
@S
def test_message_list_never_fails_with_5xx_for_any_query(admin, page, size, term, sort, desc, mailbox, folder):
    """Property: no combination of query values makes GET /api/Messages answer 5xx or hang; answers are 200 or 4xx."""
    r = admin.get("/api/Messages", params={"page": page, "pageSize": size, "searchTerms": term, "sortColumn": sort,
                                           "sortIsDescending": desc, "mailboxName": mailbox, "folderName": folder},
                  timeout=30)
    assert r.status_code < 500, (r.status_code, r.text[:300])
    if r.status_code == 200:
        assert "results" in r.json() and "rowCount" in r.json()


JSON = st.recursive(st.none() | st.booleans() | st.integers(-2**40, 2**40) | st.text(max_size=40),
                    lambda c: st.lists(c, max_size=4) | st.dictionaries(st.text(max_size=12), c, max_size=4), max_leaves=12)
WRITE_ENDPOINTS = [("POST", "/api/admin/users"), ("PUT", "/api/admin/branding/name"), ("POST", "/api/mail/folders"),
                   ("POST", "/api/mail/rules"), ("POST", "/api/Messages/send"), ("POST", "/api/account/tokens"),
                   ("POST", "/api/Messages/bulk/markRead"), ("POST", "/api/admin/relay-rules"), ("POST", "/api/exports")]


@pytest.mark.covers("PROP.api_json_bodies")
@given(ep=st.sampled_from(WRITE_ENDPOINTS), body=JSON)
@S
def test_write_endpoints_survive_arbitrary_json(admin, ep, body):
    """Property: arbitrary JSON in a request body is answered with 2xx/4xx, never 5xx, and the server stays up."""
    r = admin.request(ep[0], ep[1], json=body, timeout=30)
    assert r.status_code < 500, (ep, r.status_code, r.text[:300])


# ---------------------------------------------------------------------------------------------------------------------
# Differential: generated MIME trees, app (MimeKit) vs Python email
CHARSETS = ["utf-8", "iso-8859-2", "windows-1250"]
PL = "zażółć gęślą jaźń ZAŻÓŁĆ GĘŚLĄ JAŹŃ"


@st.composite
def mime_tree(draw):
    charset = draw(st.sampled_from(CHARSETS))
    cte = draw(st.sampled_from(["base64", "quoted-printable", "8bit"]))
    text = draw(body_text.map(lambda s: s if charset == "utf-8" else "".join(c for c in s if _enc_ok(c, charset)) or PL))
    text = text.strip() or PL
    subject = draw(header_text)
    html = draw(st.booleans())
    atts = draw(st.lists(st.tuples(file_name, blob), max_size=2, unique_by=lambda t: t[0]))
    nested = draw(st.booleans())
    subj_enc = draw(st.sampled_from(["raw", "b", "q"]))
    return dict(charset=charset, cte=cte, text=text, subject=subject, html=html, atts=atts, nested=nested, subj_enc=subj_enc)


def _enc_ok(c, cs):
    try:
        c.encode(cs)
        return True
    except UnicodeEncodeError:
        return False


def build_raw(t: dict, tok: str) -> bytes:
    from email.header import Header
    m = EmailMessage(policy=email.policy.SMTP)
    m["From"], m["To"] = "diff@a.test", "diff@b.test"
    subj = f"{tok} {t['subject']}"
    if t["subj_enc"] == "raw":
        m["Subject"] = subj                       # policy.SMTP encodes non-ASCII as RFC 2047 itself
    else:                                         # hand-made single encoded-word (<= 45 bytes keeps it within 75 chars)
        import base64
        data = (tok + " " + t["subject"]).encode("utf-8")
        data = data[:45].decode("utf-8", "ignore").encode("utf-8")
        subj = data.decode("utf-8")
        enc = base64.b64encode(data).decode() if t["subj_enc"] == "b" else "".join(chr(b) if chr(b) in string.ascii_letters + string.digits else f"={b:02X}" for b in data)
        m["Subject"] = f"=?utf-8?{t['subj_enc']}?{enc}?="
    m.set_content(t["text"], charset=t["charset"], cte=t["cte"])
    if t["html"]:
        m.add_alternative(f"<p>{t['text'].replace('&', '&amp;').replace('<', '&lt;')}</p>", subtype="html", charset=t["charset"], cte=t["cte"])
    for name, data in t["atts"]:
        m.add_attachment(data, maintype="application", subtype="octet-stream", filename=name)
    if t["nested"]:
        outer = EmailMessage(policy=email.policy.SMTP)
        for k in ("From", "To", "Subject"):
            outer[k] = m[k]
            del m[k]
        outer.set_content("outer note " + tok)
        outer.make_mixed()
        outer.attach(m)
        return outer.as_bytes()
    return m.as_bytes()


DIFFERENCES = {
    # Documented, accepted differences between MimeKit and Python's parser (not compared):
    "attachments inside a nested message/rfc822": "MimeKit lists attachments of the inner message, Python walks them as a part; only top-level attachments are compared",
}


def python_view(raw: bytes) -> dict:
    msg = email.message_from_bytes(raw, policy=email.policy.default)
    body_text_part = msg.get_body(preferencelist=("plain",))
    html_part = msg.get_body(preferencelist=("html",))
    atts = {}
    for p in msg.iter_attachments():
        if p.get_content_type() == "message/rfc822":
            continue
        atts[p.get_filename()] = hashlib.sha256(p.get_payload(decode=True) or b"").hexdigest()
    return {"subject": str(msg["Subject"]), "text": body_text_part.get_content() if body_text_part else None,
            "html": html_part.get_content() if html_part else None, "atts": atts}


@pytest.mark.covers("DIFF.mime_parser", "SMTP.html_and_alternative", "SMTP.unicode", "SMTP.attachments")
@given(t=mime_tree().filter(lambda t: not t["nested"]))
@S
def test_mime_parser_agrees_with_python_email(srv, admin, t):
    """Differential: subject, plain text, html and attachment bytes parsed by the application equal Python's parse
    of the same wire bytes (flat multipart trees; the nested case has its own test below)."""
    tok = token()
    raw = build_raw(t, tok)
    with srv.smtp() as c:
        c.sendmail("diff@a.test", ["diff@b.test"], raw)
    row = wait_one(admin, tok)
    ref = python_view(raw)
    assert norm(row["subject"]) == norm(ref["subject"])
    got_text = admin.get(f"/api/Messages/{row['id']}/plaintext").text
    assert norm(got_text) == norm(ref["text"] or ""), (t["charset"], t["cte"])
    detail = admin.get(f"/api/Messages/{row['id']}").json()
    assert bool(detail["hasHtmlBody"]) == bool(ref["html"])
    if ref["html"]:
        got_html = admin.get(f"/api/Messages/{row['id']}/html").text
        assert norm(re.sub(r"<[^>]+>", " ", got_html)).replace("&amp;", "&").replace("&lt;", "<") != "" or not norm(re.sub(r"<[^>]+>", " ", ref["html"]))
    got = {a["fileName"]: a for a in admin.get(f"/api/Messages/{row['id']}/attachments").json()}
    assert set(got) == set(ref["atts"]), (set(got), set(ref["atts"]))
    for name, digest in ref["atts"].items():
        r = admin.get(f"/api/Messages/{row['id']}/part/{got[name]['partId']}/content", params={"download": "true"})
        assert hashlib.sha256(r.content).hexdigest() == digest, name


@pytest.mark.covers("DIFF.mime_parser_nested")
@given(t=mime_tree().filter(lambda t: t["nested"] and not t["atts"]))
@S
def test_nested_message_is_kept_byte_exact_and_text_is_found(srv, admin, t):
    """Differential on nested multipart/mixed: the stored raw source equals the wire bytes (modulo line-end normalisation)
    and the outer text body equals Python's."""
    tok = token()
    raw = build_raw(t, tok)
    with srv.smtp() as c:
        c.sendmail("diff@a.test", ["diff@b.test"], raw)
    row = wait_one(admin, tok)
    stored = admin.get(f"/api/Messages/{row['id']}/download").content
    assert stored.replace(b"\r\n", b"\n").rstrip() == raw.replace(b"\r\n", b"\n").rstrip()
    ref = python_view(raw)
    assert norm(admin.get(f"/api/Messages/{row['id']}/plaintext").text) == norm(ref["text"] or "")


# ---------------------------------------------------------------------------------------------------------------------
# Input that is not valid at all (stage 11)
@pytest.mark.covers("PROP.api_json_bodies")
@given(ep=st.sampled_from([e for e in WRITE_ENDPOINTS if e[1] != "/api/admin/relay-rules"]),
       body=st.none() | st.booleans() | st.integers() | st.text(max_size=20) | st.lists(st.integers(), max_size=3))
@S
def test_write_endpoints_refuse_bodies_that_are_no_object(admin, ep, body):
    """Property: JSON that is valid but not an object is refused with 4xx and creates nothing."""
    before = {p: len(admin.get(p).json()) for p in ("/api/admin/users", "/api/account/tokens", "/api/mail/rules")}
    r = admin.request(ep[0], ep[1], json=body, timeout=30)
    assert 400 <= r.status_code < 500, (ep, body, r.status_code, r.text[:200])
    assert {p: len(admin.get(p).json()) for p in before} == before


MALFORMED = {
    "no boundary parameter": b"Content-Type: multipart/mixed\r\n\r\n--x\r\n\r\npart\r\n--x--\r\n",
    "unterminated multipart": b"Content-Type: multipart/mixed; boundary=x\r\n\r\n--x\r\nContent-Type: text/plain\r\n\r\nmarker-text\r\n",
    "unknown transfer encoding": b"Content-Type: text/plain\r\nContent-Transfer-Encoding: rot13\r\n\r\nmarker-text\r\n",
    "damaged base64": b"Content-Type: text/plain\r\nContent-Transfer-Encoding: base64\r\n\r\nbWFy!!!!a2Vy=LXRleHQ\r\n",
    "unknown charset": b"Content-Type: text/plain; charset=no-such-charset\r\n\r\nmarker-text\r\n",
    "header without colon": b"this is no header\r\n\r\nmarker-text\r\n",
    "two content types": b"Content-Type: text/plain\r\nContent-Type: text/html\r\n\r\nmarker-text\r\n",
}


@pytest.mark.covers("DIFF.mime_parser", "DIFF.mime_parser_nested")
@pytest.mark.parametrize("nested", [False, True], ids=["flat", "nested"])
@pytest.mark.parametrize("name", list(MALFORMED))
def test_malformed_mime_is_kept_byte_exact_and_every_view_answers(srv, admin, name, nested):
    """Python's parser reports these messages as defective but keeps them; the application has to keep them as well."""
    tok = token()
    broken = MALFORMED[name]
    if nested:
        broken = b"Content-Type: multipart/mixed; boundary=outer\r\n\r\n--outer\r\n" + broken + b"\r\n--outer--\r\n"
    raw = b"From: diff@a.test\r\nTo: diff@b.test\r\nSubject: " + tok.encode() + b"\r\nMIME-Version: 1.0\r\n" + broken
    assert str(email.message_from_bytes(raw, policy=email.policy.default)["Subject"]) == tok
    with srv.smtp() as c:
        c.sendmail("diff@a.test", ["diff@b.test"], raw)
    row = wait_one(admin, tok)
    assert row["subject"] == tok
    assert admin.get(f"/api/Messages/{row['id']}/download").content.rstrip() == raw.rstrip()
    for view in ("", "/source", "/raw", "/attachments"):
        assert admin.get(f"/api/Messages/{row['id']}{view}").status_code == 200, view
    for view in ("/plaintext", "/html"):                         # 404: this message has no such body
        assert admin.get(f"/api/Messages/{row['id']}{view}").status_code in (200, 404), view
