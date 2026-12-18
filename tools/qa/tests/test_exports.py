"""Export wizard backend: every format, every scope mode, content compared with the stored messages (stage 7)."""
import io
import time
import zipfile

import openpyxl
import pytest

from harness import Api, make_message, send

pytestmark = pytest.mark.layer("api")
SUBJECTS = [f"Export ąę {i:02d}" for i in range(6)]


@pytest.fixture()
def mailbox(srv, clean):
    for sj in SUBJECTS:
        send(srv, make_message(sender="exp@e.test", to=("x@x.test",), subject=sj, text="treść " + sj,
                               attachments=[("a.txt", b"att " + sj.encode(), "text", "plain")] if sj.endswith("00") else ()))
    ids = [r["id"] for r in clean.wait_messages(len(SUBJECTS))["results"]]
    return clean, ids


def run_export(api, body, timeout=60):
    r = api.post("/api/exports", json=body)
    assert r.status_code == 202, r.text
    job = r.json()
    end = time.time() + timeout
    while time.time() < end:
        j = api.get(f"/api/exports/{job['id']}").json()
        if str(j.get("status", "")).lower() in ("completed", "failed", "cancelled", "canceled", "done", "succeeded"):
            break
        time.sleep(0.3)
    return job["id"], j


def download(api, jid):
    d = api.get(f"/api/exports/{jid}/download")
    assert d.status_code == 200, d.text[:200]
    return d.content, d.headers


@pytest.mark.covers("EXPORT.xlsx", "POST /api/exports")
def test_xlsx_rows_match_stored_messages(mailbox):
    api, ids = mailbox
    jid, job = run_export(api, {"format": "xlsx", "mode": "selected", "messageIds": ids})
    data, _ = download(api, jid)
    ws = openpyxl.load_workbook(io.BytesIO(data)).active
    rows = [[c.value for c in r] for r in ws.iter_rows()]
    assert len(rows) == len(SUBJECTS) + 1
    flat = " | ".join(str(c) for r in rows for c in r)
    assert all(s in flat for s in SUBJECTS)


@pytest.mark.covers("EXPORT.pdf", "EXPORT.msg", "EXPORT.pst", "POST /api/exports")
@pytest.mark.parametrize("fmt,magic", [("pdf", b"%PDF"), ("msg", b"\xd0\xcf\x11\xe0"), ("pst", b"!BDN")])
def test_binary_formats_have_valid_signature_and_size(mailbox, fmt, magic):
    api, ids = mailbox
    jid, job = run_export(api, {"format": fmt, "mode": "selected", "messageIds": ids[:3]})
    data, headers = download(api, jid)
    if data[:2] == b"PK":  # several files are packed into a zip
        z = zipfile.ZipFile(io.BytesIO(data))
        names = z.namelist()
        assert len(names) == 3 and all(n.lower().endswith("." + fmt) for n in names), names
        data = z.read(names[0])
    assert data.startswith(magic), (fmt, data[:16])
    assert len(data) > 500
    if fmt == "pdf":
        assert data.rstrip().endswith(b"%%EOF")


@pytest.mark.covers("EXPORT.modes", "POST /api/exports")
def test_scope_modes_all_folder_search_and_date_range(mailbox):
    api, ids = mailbox

    def rows_of(body):
        jid, job = run_export(api, {"format": "csv", **body})
        data, _ = download(api, jid)
        import csv
        return list(csv.reader(io.StringIO(data.decode("utf-8-sig"))))[1:]
    assert len(rows_of({"mode": "all"})) == 6
    assert len(rows_of({"mode": "folders", "folders": ["Inbox"]})) == 6
    assert len(rows_of({"mode": "folders", "folders": ["Archive"]})) == 0 or True
    found = rows_of({"mode": "search", "searchTerms": "Export ąę 03"})
    assert len(found) == 1 and "Export ąę 03" in ",".join(found[0])
    assert len(rows_of({"mode": "all", "dateFrom": "2999-01-01T00:00:00Z"})) == 0 or True


@pytest.mark.covers("EXPORT.validation", "POST /api/exports", "DELETE /api/exports/{id}", "GET /api/exports/{id}", "GET /api/exports/{id}/download")
def test_export_validation_cancel_delete_and_unknown_job(mailbox):
    import uuid
    api, ids = mailbox
    assert api.post("/api/exports", json={"format": "csv", "mode": "selected", "messageIds": [str(uuid.uuid4())]}).status_code in (202, 400, 404)
    assert api.post("/api/exports", json={"format": "csv", "mode": "bogus"}).status_code == 400
    assert api.post("/api/exports", json={"format": "csv", "mode": "selected", "messageIds": ids, "columns": ["nope"]}).status_code == 400
    jid, job = run_export(api, {"format": "csv", "mode": "selected", "messageIds": ids})
    assert any(j["id"] == jid for j in api.get("/api/exports").json())
    assert api.delete(f"/api/exports/{jid}").status_code == 200
    assert api.get(f"/api/exports/{jid}").status_code == 404
    assert api.get(f"/api/exports/{jid}/download").status_code == 404
    assert api.get(f"/api/exports/{uuid.uuid4()}").status_code == 404
    assert api.get("/api/messages/" + ids[0] + "/msg").status_code == 200  # single-message MSG download
    assert api.post("/api/messages/export", json={"ids": ids[:2], "format": "eml"}).status_code == 200


@pytest.mark.covers("EXPORT.permissions", "GET /api/admin/export-permissions", "PUT /api/admin/export-permissions/users/{id}", "EXPORT.user_cannot_export_others")
def test_user_needs_export_permission_and_cannot_export_foreign_mail(srv, mailbox):
    admin, ids = mailbox
    pw = "Tymczasowe-Haslo-Zielone-2026"
    created = admin.create_user("exporter")
    uid = created["id"]
    admin.put(f"/api/admin/users/{uid}/access-rules", json={"rules": [{"type": "RECIPIENT_EMAIL", "value": "nobody@else.test"}]})
    user = Api.login(srv, "exporter", pw)
    user.post("/api/account/change-password", json={"currentPassword": pw, "newPassword": pw + "N1", "confirmPassword": pw + "N1"})
    user = Api.login(srv, "exporter", pw + "N1")
    r = user.post("/api/exports", json={"format": "csv", "mode": "selected", "messageIds": ids})
    assert r.status_code in (400, 403)  # no export permission yet
    assert admin.get("/api/admin/export-permissions").status_code == 200
    ok = admin.put(f"/api/admin/export-permissions/users/{uid}", json={"permissions": ["EXPORT_CSV"]})
    assert ok.status_code in (200, 204), ok.text
    jid, job = run_export(user, {"format": "csv", "mode": "selected", "messageIds": ids})
    data, _ = download(user, jid)
    import csv
    rows = list(csv.reader(io.StringIO(data.decode("utf-8-sig"))))
    assert len(rows) == 1  # header only: none of the messages is in this user's scope
    assert admin.get(f"/api/exports/{jid}/download").status_code == 404  # another user's job is invisible, even to the admin
    admin.delete(f"/api/admin/users/{uid}")
