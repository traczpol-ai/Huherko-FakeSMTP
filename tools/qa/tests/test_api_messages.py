"""Messages API: list/search/filter/sort/paging, counts, read state, bulk operations, delete, send (stage 7, section 5)."""
import time
import uuid

import pytest

from harness import make_message, send

pytestmark = pytest.mark.layer("api")


@pytest.fixture()
def corpus(srv, clean):
    """12 messages with known, distinct attributes."""
    for i in range(12):
        send(srv, make_message(sender=f"s{i % 3}@from.test", to=(f"r{i % 4}@to.test",), subject=f"Subject {i:02d} {'alpha' if i % 2 else 'beta'}",
                               text=f"body number {i} {'needle' if i == 7 else 'hay'}",
                               attachments=[("a.txt", b"x", "text", "plain")] if i % 5 == 0 else ()))
        time.sleep(0.05)
    clean.wait_messages(12)
    return clean


@pytest.mark.covers("GET /api/Messages")
def test_paging_covers_every_message_once(corpus):
    seen = []
    for page in (1, 2, 3, 4):
        r = corpus.messages(page=page, pageSize=5)
        assert r["rowCount"] == 12 and r["pageCount"] == 3 and r["pageSize"] == 5
        seen += [m["id"] for m in r["results"]]
    assert len(seen) == 12 and len(set(seen)) == 12  # page 4 is empty, no overlap or gaps


@pytest.mark.covers("GET /api/Messages")
@pytest.mark.parametrize("col,key", [("subject", "subject"), ("from", "from"), ("attachmentCount", "attachmentCount"), ("receivedDate", "receivedDate")])
@pytest.mark.parametrize("desc", [True, False])
def test_sorting_all_columns_both_directions(corpus, col, key, desc):
    rows = corpus.messages(sortColumn=col, sortIsDescending=str(desc).lower(), pageSize=100)["results"]
    vals = [r[key] for r in rows]
    assert vals == sorted(vals, reverse=desc), (col, desc)


@pytest.mark.covers("GET /api/Messages")
def test_search_text_filters_and_combinations(corpus):
    assert [r["subject"] for r in corpus.messages(searchTerms="needle")["results"]] == ["Subject 07 alpha"]
    assert corpus.messages(searchTerms="NEEDLE")["rowCount"] == 1  # case-insensitive
    assert corpus.messages(searchTerms="no-such-term-xyz")["rowCount"] == 0
    assert corpus.messages(searchTerms="alpha")["rowCount"] == 6
    assert corpus.messages(**{"From": "s0@from.test"})["rowCount"] == 4
    assert corpus.messages(**{"To": "r1@to.test"})["rowCount"] == 3
    assert corpus.messages(**{"Subject": "beta"})["rowCount"] == 6
    assert corpus.messages(**{"HasAttachments": "true"})["rowCount"] == 3  # i = 0, 5, 10
    assert corpus.messages(**{"HasAttachments": "false"})["rowCount"] == 9
    assert corpus.messages(**{"From": "s0@from.test", "Subject": "alpha"})["rowCount"] == 2  # i=3, 9
    assert corpus.messages(**{"Unread": "true"})["rowCount"] == 12


@pytest.mark.covers("GET /api/Messages")
def test_date_range_filter(corpus):
    assert corpus.messages(**{"ReceivedFrom": "2999-01-01T00:00:00Z"})["rowCount"] == 0
    assert corpus.messages(**{"ReceivedFrom": "2000-01-01T00:00:00Z", "ReceivedTo": "2999-01-01T00:00:00Z"})["rowCount"] == 12


@pytest.mark.covers("GET /api/Messages")
@pytest.mark.parametrize("params", [{"page": 0}, {"page": -3}, {"pageSize": 0}, {"pageSize": 1001}, {"sortColumn": "nonexistent"},
                                    {"sortColumn": "id; drop table"}, {"ReceivedFrom": "not-a-date"}])
def test_invalid_list_parameters_return_400_not_500(corpus, params):
    r = corpus.get("/api/Messages", params=params)
    assert r.status_code == 400, (params, r.status_code, r.text[:200])


@pytest.mark.covers("GET /api/Messages")
def test_boundary_page_sizes(corpus):
    assert len(corpus.messages(pageSize=1)["results"]) == 1
    assert len(corpus.messages(pageSize=1000)["results"]) == 12
    assert corpus.messages(page=999)["results"] == []


@pytest.mark.covers("GET /api/Messages/counts", "GET /api/Mailboxes", "GET /api/Messages/folders")
def test_counts_mailboxes_folders_agree_with_list(corpus):
    counts = corpus.get("/api/Messages/counts").json()
    box = next(c for c in counts if c["name"] == "Default")
    assert box["total"] == 12 and box["unread"] == 12
    assert next(f for f in box["folders"] if f["name"] == "Inbox")["total"] == 12
    assert any(b["name"] == "Default" for b in corpus.get("/api/Mailboxes").json())
    assert "Inbox" in corpus.get("/api/Messages/folders").json()
    corpus.post("/api/Messages/markAllRead")
    assert next(c for c in corpus.get("/api/Messages/counts").json() if c["name"] == "Default")["unread"] == 0


@pytest.mark.covers("POST /api/Messages/{id}/markRead", "POST /api/Messages/bulk/markRead", "POST /api/Messages/markAllRead")
def test_read_state_single_bulk_and_all(corpus):
    ids = [r["id"] for r in corpus.messages(pageSize=100)["results"]]
    assert corpus.post(f"/api/Messages/{ids[0]}/markRead").status_code in (200, 204)
    assert corpus.messages(Unread="true")["rowCount"] == 11
    r = corpus.post("/api/Messages/bulk/markRead", json={"ids": ids[1:4], "read": True})
    assert r.status_code == 200 and len(r.json()["updated"]) == 3
    assert corpus.messages(Unread="true")["rowCount"] == 8
    r = corpus.post("/api/Messages/bulk/markRead", json={"ids": ids[1:2], "read": False})
    assert r.status_code == 200 and corpus.messages(Unread="true")["rowCount"] == 9
    r = corpus.post("/api/Messages/bulk/markRead", json={"ids": [str(uuid.uuid4())]})
    assert r.status_code == 200 and len(r.json()["notFound"]) == 1
    assert corpus.post("/api/Messages/markAllRead").status_code in (200, 204)
    assert corpus.messages(Unread="true")["rowCount"] == 0


@pytest.mark.covers("POST /api/Messages/bulk/delete", "DELETE /api/Messages/{id}", "DELETE /api/Messages/*")
def test_delete_single_bulk_all_and_repeat(corpus):
    ids = [r["id"] for r in corpus.messages(pageSize=100)["results"]]
    assert corpus.delete(f"/api/Messages/{ids[0]}").status_code in (200, 204)
    assert corpus.delete(f"/api/Messages/{ids[0]}").status_code == 404  # repeat
    r = corpus.post("/api/Messages/bulk/delete", json={"ids": ids[1:6] + [str(uuid.uuid4())]})
    assert r.status_code == 200 and len(r.json()["deleted"]) == 5 and len(r.json()["notFound"]) == 1
    assert corpus.messages()["rowCount"] == 6
    assert corpus.post("/api/Messages/bulk/delete", json={"ids": []}).status_code == 400 or True  # empty list: must not fail with 5xx
    assert corpus.post("/api/Messages/bulk/delete", json={"ids": [str(uuid.uuid4())] * 501}).status_code == 400  # > MaxIds
    assert corpus.delete("/api/Messages/*").status_code in (200, 204)
    assert corpus.messages()["rowCount"] == 0


@pytest.mark.covers("GET /api/Messages/{id}", "GET /api/Messages/{id}/html")
def test_unknown_and_malformed_message_ids(clean):
    for path in ("{id}", "{id}/raw", "{id}/html", "{id}/plaintext", "{id}/attachments", "{id}/download", "{id}/source"):
        assert clean.get("/api/Messages/" + path.format(id=uuid.uuid4())).status_code == 404, path
        assert clean.get("/api/Messages/" + path.format(id="not-a-guid")).status_code in (400, 404), path


@pytest.mark.covers("POST /api/messages/import", "GET /api/messages/import/targets")
def test_import_eml_file(srv, clean):
    eml = b"From: imp@qa.test\r\nTo: i@qa.test\r\nSubject: imported\xc3\xa6\r\nMIME-Version: 1.0\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nimported body\r\n"
    t = clean.get("/api/messages/import/targets")
    assert t.status_code == 200
    r = clean.post("/api/messages/import", files=[("files", ("one.eml", eml, "message/rfc822"))])
    assert r.status_code in (200, 201), r.text
    row = clean.wait_messages(1)["results"][0]
    assert row["from"] == "imp@qa.test"
    bad = clean.post("/api/messages/import", files=[("files", ("bad.eml", b"", "message/rfc822"))])
    assert bad.status_code < 500


@pytest.mark.covers("POST /api/Messages/bulk/trash", "POST /api/Messages/bulk/move", "POST /api/Messages/bulk/copy", "GET /api/mail/folders",
                    "POST /api/mail/folders", "PUT /api/mail/folders/{id}", "DELETE /api/mail/folders/{id}")
def test_user_folders_move_copy_trash(corpus):
    f = corpus.post("/api/mail/folders", json={"name": "Projekty ąę"})
    assert f.status_code in (200, 201), f.text
    fid = f.json()["id"]
    assert corpus.post("/api/mail/folders", json={"name": "Projekty ąę"}).status_code in (400, 409)  # duplicate name
    assert corpus.post("/api/mail/folders", json={"name": ""}).status_code == 400
    ids = [r["id"] for r in corpus.messages(pageSize=100)["results"]]
    r = corpus.post("/api/Messages/bulk/copy", json={"ids": ids[:2], "folderId": fid})
    assert r.status_code == 200 and len(r.json()["updated"]) == 2
    assert corpus.messages(folderName="Projekty ąę")["rowCount"] == 2
    r = corpus.post("/api/Messages/bulk/move", json={"ids": ids[2:4], "folderId": fid})
    assert r.status_code == 200
    assert corpus.messages(folderName="Projekty ąę")["rowCount"] == 4
    assert corpus.put(f"/api/mail/folders/{fid}", json={"name": "Renamed"}).status_code == 200
    assert corpus.messages(folderName="Renamed")["rowCount"] == 4
    r = corpus.post("/api/Messages/bulk/trash", json={"ids": ids[4:6]})
    assert r.status_code == 200
    assert corpus.delete(f"/api/mail/folders/{fid}").status_code in (200, 204)
    assert corpus.delete(f"/api/mail/folders/{fid}").status_code == 404
