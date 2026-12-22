"""Contract sweep over EVERY operation in the live OpenAPI document (stage 7, section 5).

For each operation: (1) an anonymous call is refused unless the operation is public by design, (2) an administrator
sending fabricated ids, an empty body or malformed JSON never gets a 5xx or a hang. The operation list comes from the
running application, so a new endpoint is picked up automatically (and shows as covered by this sweep in the matrix).
"""
import json
import re
import uuid

import pytest
import requests

pytestmark = pytest.mark.layer("api")

PUBLIC = {"POST /api/account/login", "POST /api/account/login/passkey", "GET /api/branding", "GET /api/branding/logo",
          "GET /api/account/entra/status", "GET /api/account/entra/login", "GET /api/account/entra/callback", "GET /api/health",
          "GET /api/account/me", "POST /api/account/passkeys/options", "POST /api/account/logout"}
SKIP_ADMIN = {"POST /api/account/logout"}  # would end the shared session


def operations(admin):
    doc = admin.get("/api/v1/swagger.json").json()
    for path, item in doc["paths"].items():
        for method, op in item.items():
            if method in ("get", "post", "put", "delete", "patch"):
                yield method.upper(), path, op


def fill(path, op):
    def sub(m):
        name = m.group(1)
        return "1" if name == "partid" else str(uuid.uuid4())
    url = re.sub(r"\{([^}]+)\}", sub, path)
    return url.replace("*", "x") if "/*" in url else url


def test_every_operation_in_the_document_is_listed(admin):
    ops = list(operations(admin))
    assert len(ops) >= 170


@pytest.mark.covers("API.sweep.anonymous")
def test_anonymous_calls_are_refused_except_public_operations(srv, admin):
    failures = []
    for method, path, op in operations(admin):
        key = f"{method} {path}"
        if key in PUBLIC or path.startswith("/api/branding"):
            continue
        r = requests.request(method, srv.base + fill(path, op), json={} if method in ("POST", "PUT") else None, timeout=30)
        if r.status_code not in (401, 403, 404):
            failures.append((key, r.status_code))
    assert not failures, failures


@pytest.mark.covers("API.sweep.admin_robustness")
@pytest.mark.parametrize("body", [None, "{}", "{not json", '{"ids":"x","name":123}'], ids=["nobody", "empty", "malformed", "wrongtypes"])
def test_admin_calls_with_garbage_never_fail_with_5xx(admin, body):
    bad = []
    for method, path, op in operations(admin):
        key = f"{method} {path}"
        if key in SKIP_ADMIN or (method in ("DELETE",) and "{" not in path and path not in ("/api/admin/csp-reports",)):
            continue  # collection-wide deletes are exercised by dedicated tests
        kw = {}
        if method in ("POST", "PUT") and body is not None:
            kw = {"data": body, "headers": {"Content-Type": "application/json"}}
        try:
            r = admin.request(method, fill(path, op), timeout=40, **kw)
        except requests.RequestException as e:
            bad.append((key, repr(e)))
            continue
        if r.status_code >= 500:
            bad.append((key, r.status_code, r.text[:160]))
    assert not bad, bad


@pytest.mark.covers("API.sweep.anonymous", "GET /api/health", "GET /api/branding", "GET /api/account/me", "GET /api/account/entra/status")
def test_public_operations_answer_without_an_account(srv):
    """The counterpart of the sweep: what the sign-in page needs must keep working for somebody who is not signed in."""
    for path in ("/api/health", "/api/branding", "/api/account/me", "/api/account/entra/status"):
        r = requests.get(srv.base + path, timeout=20)
        assert r.status_code == 200, (path, r.status_code)
        assert not re.search(r"passwordHash|clientSecret|connectionString|/tmp/", r.text, re.I), path
    assert requests.get(srv.base + "/api/account/me", timeout=20).json().get("isAuthenticated", False) is False
