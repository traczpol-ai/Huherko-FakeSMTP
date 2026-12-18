"""Regression tests for defects found by the stage 7 test run (each fails on the code before its fix)."""
import pytest

from harness import make_message, send

pytestmark = pytest.mark.layer("regression")


@pytest.mark.covers("GET /api/Messages/{id}/raw", "GET /api/Messages/{id}/download", "BUG.QA-001")
def test_qa001_raw_source_of_multipart_8bit_message_is_not_mojibake(srv, clean):
    """QA-001: /raw decoded 8-bit UTF-8 multipart sources as Latin-1 ('ą' became 'Ä')."""
    msg = make_message(text="ąęć-" * 3, subject="x", html_body="<p>ąęć</p>",
                       attachments=[("x.bin", b"\x00\x01\x02" * 3, "application", "octet-stream")])
    send(srv, msg)
    mid = clean.wait_messages(1)["results"][0]["id"]
    raw_text = clean.get(f"/api/Messages/{mid}/raw").content.decode("utf-8")
    assert "ąęć-ąęć-ąęć-" in raw_text and "<p>ąęć</p>" in raw_text
    download = clean.get(f"/api/Messages/{mid}/download").content.decode("utf-8")  # bytes were always faithful
    assert "ąęć-ąęć-ąęć-" in download


@pytest.mark.covers("GET /api/Messages/{id}/part/{partid}/raw", "BUG.QA-001")
def test_qa001_part_source_keeps_utf8_text(srv, clean):
    send(srv, make_message(text="zażółć", html_body="<p>gęślą</p>"))
    mid = clean.wait_messages(1)["results"][0]["id"]
    parts = clean.get(f"/api/Messages/{mid}").json()["parts"]
    flat = []
    def walk(ps):
        for p in ps:
            flat.append(p); walk(p.get("childParts") or [])
    walk(parts)
    texts = [clean.get(f"/api/Messages/{mid}/part/{p['id']}/raw").text for p in flat if p.get("id")]
    joined = "\n".join(texts)
    assert "zażółć" in joined and "gęślą" in joined


@pytest.mark.covers("BUG.QA-O4", "PUT /api/admin/branding/name")
def test_qa_o4_branding_name_is_not_reset_by_a_body_without_instance_name(srv, admin):
    assert admin.put("/api/admin/branding/name", json={"instanceName": "Keep Me"}).status_code == 200
    for body in ({"instance_name": "typo"}, {}, {"instanceName": None}):
        assert admin.put("/api/admin/branding/name", json=body).status_code == 400, body
    assert "Keep Me" in admin.get("/api/admin/branding").text  # still there
    assert admin.put("/api/admin/branding/name", json={"instanceName": ""}).status_code == 200  # explicit reset still works
    assert "Keep Me" not in admin.get("/api/admin/branding").text
