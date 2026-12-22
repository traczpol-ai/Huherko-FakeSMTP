"""SMTP -> processing -> storage -> API -> export, compared against the source (stage 7, sections 3 and 6)."""
import concurrent.futures as cf
import csv
import hashlib
import io
import os
import socket
import time
import zipfile

import pytest

from harness import make_message, send

pytestmark = pytest.mark.layer("smtp")


def stored(admin, mid):
    return admin.get(f"/api/Messages/{mid}").json()


def raw(admin, mid):
    r = admin.get(f"/api/Messages/{mid}/raw")
    assert r.status_code == 200
    return r.content


@pytest.mark.covers("SMTP.receive", "GET /api/Messages", "GET /api/Messages/{id}", "GET /api/Messages/{id}/plaintext")
def test_plain_text_message_is_stored_with_exact_fields(srv, clean):
    send(srv, make_message(sender="alice@a.test", to=("bob@b.test",), subject="Hello 1", text="Line one\nLine two"))
    page = clean.wait_messages(1)
    row = page["results"][0]
    assert (row["from"], row["to"], row["subject"]) == ("alice@a.test", ["bob@b.test"], "Hello 1")
    assert row["attachmentCount"] == 0 and row["isUnread"] is True
    detail = stored(clean, row["id"])
    assert detail["subject"] == "Hello 1" and detail["hasPlainTextBody"] and not detail["hasHtmlBody"]
    assert clean.get(f"/api/Messages/{row['id']}/plaintext").text.replace("\r\n", "\n").strip() == "Line one\nLine two"


@pytest.mark.covers("SMTP.html_and_alternative", "GET /api/Messages/{id}/html")
def test_html_alternative(srv, clean):
    send(srv, make_message(text="plain", html_body="<p>Hello <b>world</b></p>"))
    mid = clean.wait_messages(1)["results"][0]["id"]
    d = stored(clean, mid)
    assert d["hasHtmlBody"] and d["hasPlainTextBody"]
    body = clean.get(f"/api/Messages/{mid}/html").text
    assert "<b>world</b>" in body


@pytest.mark.covers("SMTP.multiple_recipients", "SMTP.envelope_bcc")
def test_many_recipients_and_bcc_envelope(srv, clean):
    to = [f"to{i}@t.test" for i in range(3)]
    msg = make_message(to=to, cc=["cc@t.test"])
    refused = send(srv, msg, to_addrs=to + ["cc@t.test", "hidden-bcc@t.test"])
    assert refused == {}
    row = clean.wait_messages(1)["results"][0]
    assert set(row["to"]) == set(to + ["cc@t.test", "hidden-bcc@t.test"])  # envelope, as delivered
    hdr = clean.get(f"/api/Messages/{row['id']}/raw").text
    assert "hidden-bcc" not in hdr  # Bcc never leaks into the stored headers


@pytest.mark.covers("SMTP.recipient_limit")
def test_hundred_recipients_in_one_transaction(srv, clean):
    to = [f"r{i}@bulk.test" for i in range(100)]
    send(srv, make_message(to=to[:2]), to_addrs=to)
    row = clean.wait_messages(1)["results"][0]
    assert len(row["to"]) == 100


@pytest.mark.covers("SMTP.unicode", "GET /api/Messages")
def test_polish_and_unicode_roundtrip(srv, clean):
    subject = "Zażółć gęślą jaźń — 日本語 — 😀"
    body = "Treść: ąćęłńóśźż ĄĆĘŁŃÓŚŹŻ, 漢字, emoji 😀"
    send(srv, make_message(subject=subject, text=body, html_body="<p>" + body + "</p>"))
    row = clean.wait_messages(1)["results"][0]
    assert row["subject"] == subject
    assert body in clean.get(f"/api/Messages/{row['id']}/plaintext").text
    assert body in clean.get(f"/api/Messages/{row['id']}/html").text
    assert [m["id"] for m in clean.messages(searchTerms="zażółć")["results"]] == [row["id"]]  # case/diacritics search


@pytest.mark.covers("SMTP.long_subject")
@pytest.mark.parametrize("n", [1, 78, 998, 5000])
def test_long_subjects_are_kept_whole(srv, clean, n):
    subject = ("Temat-" * (n // 6 + 1))[:n]
    send(srv, make_message(subject=subject))
    row = clean.wait_messages(1)["results"][0]
    assert row["subject"] == subject


@pytest.mark.covers("SMTP.attachments", "GET /api/Messages/{id}/attachments", "GET /api/Messages/{id}/part/{partid}/content")
def test_attachments_are_byte_exact(srv, clean):
    blobs = {"a.bin": os.urandom(100_000), "zażółć.txt": "tekst ąę\n".encode(), "empty.dat": b""}
    atts = [(n, b, "application", "octet-stream") for n, b in blobs.items()]
    send(srv, make_message(attachments=atts))
    row = clean.wait_messages(1)["results"][0]
    assert row["attachmentCount"] == 3
    listed = clean.get(f"/api/Messages/{row['id']}/attachments").json()
    assert sorted(a["fileName"] for a in listed) == sorted(blobs)
    for a in listed:
        got = clean.get(f"/api/Messages/{row['id']}/part/{a['partId']}/content", params={"download": "true"})
        assert got.status_code == 200
        assert hashlib.sha256(got.content).hexdigest() == hashlib.sha256(blobs[a["fileName"]]).hexdigest(), a["fileName"]


@pytest.mark.covers("SMTP.large_message")
def test_large_message_20mb_is_stored_exactly(srv, clean):
    data = os.urandom(15 * 1024 * 1024)
    send(srv, make_message(attachments=[("big.bin", data, "application", "octet-stream")]))
    row = clean.wait_messages(1, timeout=60)["results"][0]
    a = clean.get(f"/api/Messages/{row['id']}/attachments").json()[0]
    got = clean.get(f"/api/Messages/{row['id']}/part/{a['partId']}/content", params={"download": "true"}).content
    assert hashlib.sha256(got).digest() == hashlib.sha256(data).digest()


@pytest.mark.covers("SMTP.message_size_limit")
def test_message_over_size_limit_is_rejected_and_not_stored(srv, clean):
    # default MaxMessageSize is 50 MiB; the declared SIZE must be refused up front
    with srv.smtp() as c:
        c.ehlo()
        code, msg = c.docmd("MAIL FROM:<a@a.test> SIZE=" + str(60 * 1024 * 1024))
        assert code >= 500, (code, msg)
    time.sleep(0.5)
    assert clean.messages()["rowCount"] == 0


@pytest.mark.covers("SMTP.aborted_connections")
def test_aborted_connections_leave_no_partial_message(srv, clean):
    # 1) drop after DATA started
    s = socket.create_connection(("127.0.0.1", srv.smtp_port), timeout=10)
    f = s.makefile("rwb")
    f.readline()
    for cmd in (b"EHLO x\r\n", b"MAIL FROM:<a@a.test>\r\n", b"RCPT TO:<b@b.test>\r\n", b"DATA\r\n"):
        f.write(cmd); f.flush()
        line = f.readline()
        while line[3:4] == b"-":
            line = f.readline()
    f.write(b"Subject: partial\r\n\r\nhalf a bod"); f.flush()
    s.close()
    # 2) drop right after greeting
    socket.create_connection(("127.0.0.1", srv.smtp_port), timeout=10).close()
    # 3) RSET and QUIT without data
    with srv.smtp() as c:
        c.mail("x@x.test"); c.rset()
    time.sleep(1)
    assert clean.messages()["rowCount"] == 0
    # reconnect works and the server is healthy
    send(srv, make_message(subject="after abort"))
    assert clean.wait_messages(1)["results"][0]["subject"] == "after abort"


@pytest.mark.covers("SMTP.reconnect")
def test_reconnect_many_sequential_sessions(srv, clean):
    for i in range(30):
        send(srv, make_message(subject=f"seq {i}"))
    page = clean.wait_messages(30)
    assert sorted(r["subject"] for r in page["results"]) == sorted(f"seq {i}" for i in range(30))


@pytest.mark.covers("SMTP.concurrent")
def test_concurrent_delivery_no_loss_no_duplicates(srv, clean):
    n = 100
    def one(i):
        send(srv, make_message(subject=f"conc {i:03d}", message_id=f"<conc{i}@qa.test>", text=f"body {i}"))
        return i
    with cf.ThreadPoolExecutor(20) as ex:  # below the default per-client limit of 25
        list(ex.map(one, range(n)))
    page = clean.wait_messages(n, timeout=60)
    subjects = [r["subject"] for r in page["results"]]
    assert page["rowCount"] == n and len(set(subjects)) == n


@pytest.mark.covers("SMTP.eml_roundtrip", "GET /api/Messages/{id}/download", "GET /api/Messages/{id}/raw", "GET /api/Messages/{id}/source")
def test_stored_source_matches_sent_source(srv, clean):
    msg = make_message(sender="s@s.test", to=("r@r.test",), subject="Źródło", text="ą" * 50,
                       html_body="<p>ą</p>", attachments=[("x.bin", b"\x00\x01\x02" * 300, "application", "octet-stream")],
                       extra_headers={"X-QA-Run": "run-42"}, message_id="<src@qa.test>")
    sent = msg.as_bytes()
    send(srv, msg)
    mid = clean.wait_messages(1)["results"][0]["id"]
    got_raw, got_dl = raw(clean, mid), clean.get(f"/api/Messages/{mid}/download").content
    for got in (got_raw, got_dl):
        assert b"X-QA-Run: run-42" in got and b"Message-ID: <src@qa.test>" in got
        # body (after the header block) identical to what was sent; the server may add Received/Return-Path headers
        norm = lambda x: x.replace(b"\r\n", b"\n")
        # Observation QA-O1 (documented, not changed): the stored source lacks the final line break before the
        # DATA terminator, hence rstrip.
        assert norm(sent).split(b"\n\n", 1)[1].rstrip() == norm(got).split(b"\n\n", 1)[1].rstrip()


@pytest.mark.covers("EXPORT.eml", "POST /api/exports", "GET /api/exports/{id}", "GET /api/exports/{id}/download", "GET /api/exports/options")
def test_export_eml_and_csv_match_source(srv, clean):
    subjects = [f"Eksport {i} ąę" for i in range(5)]
    for sj in subjects:
        send(srv, make_message(sender="e@e.test", to=("x@x.test",), subject=sj, text="tekst " + sj))
    ids = [r["id"] for r in clean.wait_messages(5)["results"]]

    def run(fmt, **extra):
        r = clean.post("/api/exports", json={"format": fmt, "mode": "selected", "messageIds": ids, **extra})
        assert r.status_code == 202, r.text
        job = r.json()
        for _ in range(100):
            j = clean.get(f"/api/exports/{job['id']}").json()
            if j["status"] in ("Completed", "Failed", "Cancelled", "Done") or j.get("completedAt"):
                break
            time.sleep(0.3)
        d = clean.get(f"/api/exports/{job['id']}/download")
        assert d.status_code == 200, (j, d.text[:200])
        return d.content, j

    content, _ = run("csv")
    rows = list(csv.reader(io.StringIO(content.decode("utf-8-sig"))))
    assert len(rows) == 6  # header + 5
    flat = "\n".join(",".join(r) for r in rows)
    for sj in subjects:
        assert sj in flat

    content, _ = run("eml")
    z = zipfile.ZipFile(io.BytesIO(content))
    emls = [z.read(n) for n in z.namelist() if n.lower().endswith(".eml")]
    assert len(emls) == 5
    joined = b"\n".join(emls).decode("utf-8", "replace")
    for sj in subjects:
        assert "tekst " + sj in joined


@pytest.mark.covers("E2E.full_lifecycle", "DELETE /api/Messages/{id}")
def test_full_lifecycle_send_find_open_download_delete(srv, clean):
    blob = os.urandom(5000)
    send(srv, make_message(subject="Lifecycle-777", attachments=[("l.bin", blob, "application", "octet-stream")]))
    found = clean.wait_messages(1, searchTerms="Lifecycle-777")["results"][0]
    mid = found["id"]
    assert stored(clean, mid)["subject"] == "Lifecycle-777"
    a = clean.get(f"/api/Messages/{mid}/attachments").json()[0]
    assert clean.get(f"/api/Messages/{mid}/part/{a['partId']}/content", params={"download": "true"}).content == blob
    assert clean.delete(f"/api/Messages/{mid}").status_code in (200, 204)
    assert clean.get(f"/api/Messages/{mid}").status_code == 404
    assert clean.messages(searchTerms="Lifecycle-777")["rowCount"] == 0


@pytest.mark.covers("SMTP.connection_limit_per_client")
def test_default_per_client_connection_limit_refuses_with_421_and_recovers(srv, clean):
    """MaxConnectionsPerClient defaults to 25: connection 26+ gets a clean 421, and slots free up when released."""
    held, refused = [], 0
    try:
        for _ in range(30):
            try:
                held.append(srv.smtp())
            except Exception as e:  # smtplib.SMTPConnectError
                assert getattr(e, "smtp_code", None) == 421, e
                refused += 1
        assert len(held) == 25 and refused == 5
    finally:
        for c in held:
            try:
                c.close()
            except Exception:
                pass
    time.sleep(1)
    send(srv, make_message(subject="after limit"))
    assert clean.wait_messages(1)["results"][0]["subject"] == "after limit"


@pytest.mark.covers("SMTP.eml_roundtrip", "GET /api/Messages/{id}/download", "GET /api/Messages/{id}/raw", "GET /api/Messages/{id}/source")
def test_source_of_an_unknown_or_deleted_message_is_not_found(srv, clean):
    send(srv, make_message(subject="source-gone"))
    mid = clean.wait_messages(1)["results"][0]["id"]
    assert clean.delete(f"/api/Messages/{mid}").status_code == 200
    for gone in (mid, "11111111-2222-3333-4444-555555555555"):
        for view in ("raw", "download", "source"):
            r = clean.get(f"/api/Messages/{gone}/{view}")
            assert r.status_code == 404 and "source-gone" not in r.text, (gone, view, r.status_code)


@pytest.mark.covers("E2E.full_lifecycle", "DELETE /api/Messages/{id}")
@pytest.mark.parametrize("body", ["", "x" * 70 + "\n", ("0123456789" * 7 + "\n") * 120_000], ids=["empty", "one-line", "8-MB"])
def test_full_lifecycle_of_the_smallest_and_of_a_large_message(srv, clean, body):
    send(srv, make_message(subject="Lifecycle-size", text=body))
    mid = clean.wait_messages(1, searchTerms="Lifecycle-size", timeout=60)["results"][0]["id"]
    text = clean.get(f"/api/Messages/{mid}/plaintext").text
    assert text.replace("\r\n", "\n").rstrip("\n") == body.rstrip("\n")
    assert clean.get(f"/api/Messages/{mid}/attachments").json() == []
    assert clean.delete(f"/api/Messages/{mid}").status_code == 200
    assert clean.messages()["rowCount"] == 0 and clean.get(f"/api/Messages/{mid}").status_code == 404
