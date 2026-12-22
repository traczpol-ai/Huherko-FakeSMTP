"""Boundary values and roles for EVERY operation in the live OpenAPI document (stage 11).

test_api_sweep.py sends the same few bodies everywhere. Here the bodies and the query strings are built from the schema of
each operation: every property in turn gets null, an empty, a very long, a zero, a negative, the smallest and the largest
value, a list of nulls and the empty id, while the others keep a plausible value. Any 5xx, dropped connection or stack trace
is a defect. A second test calls every administrator operation as an ordinary user. New endpoints are included by themselves.
"""
import os
import re
import uuid

import pytest
import requests

from harness import Api, Server
from test_api_sweep import operations

pytestmark = pytest.mark.layer("api")
EMPTY_ID = "00000000-0000-0000-0000-000000000000"
ENDS_SESSION = {"POST /api/account/logout"}
VALUES = {
    "string": [None, "", " ", "x" * 70_000, "\u0000", "\U0001F600\u202e%s{0}", "'\"<b>--", 5],
    "integer": [None, 0, -1, 2**31 - 1, -2**31, 2**63, "1", 1.5],
    "number": [None, 0, -1, 1e308, "x"],
    "boolean": [None, "true", 1],
    "array": [None, [], [None], [[]], ["x"] * 2000, "x"],
    "object": [None, {}, [], "x"],
}


@pytest.fixture()
def own():
    # Each part changes settings and sends wrong passwords (the account is locked afterwards), so each has its own instance,
    # without the API rate limit it would run into.
    s = Server(env={"SERVEROPTIONS__APIRATELIMITPERMINUTE": "0", "SERVEROPTIONS__APIANONYMOUSRATELIMITPERMINUTE": "0"}).start()
    yield s
    s.cleanup()


def kind(schema):
    t = schema.get("type")
    return (next((x for x in t if x != "null"), "object") if isinstance(t, list) else t) or "object"


def resolve(doc, schema):
    for _ in range(10):
        inner = schema.get("oneOf") or schema.get("allOf") or schema.get("anyOf")
        if "$ref" in schema:
            schema = doc["components"]["schemas"][schema["$ref"].split("/")[-1]]
        elif inner and not schema.get("properties"):
            schema = next((s for s in inner if s.get("type") != "null"), inner[0])
        else:
            break
    return schema


def plausible(doc, schema, depth=0):
    s = resolve(doc, schema)
    if s.get("enum"):
        return s["enum"][0]
    k = kind(s)
    if k == "string":
        return str(uuid.uuid4()) if s.get("format") in ("guid", "uuid") else "2026-01-01T00:00:00Z" if s.get("format") == "date-time" else "a"
    if k in ("integer", "number"):
        return 1
    if k == "boolean":
        return False
    if k == "array":
        return [plausible(doc, s.get("items", {}), depth + 1)] if depth < 3 else []
    return {n: plausible(doc, p, depth + 1) for n, p in s.get("properties", {}).items()} if depth < 3 else {}


def variants(doc, schema):
    """The plausible value with one place at a time replaced by a boundary value, two levels deep."""
    s = resolve(doc, schema)
    k = kind(s)
    yield from VALUES[k]
    if s.get("format") in ("guid", "uuid"):
        yield EMPTY_ID
    if k == "object":
        for name, p in s.get("properties", {}).items():
            for v in VALUES[kind(resolve(doc, p))] + ([EMPTY_ID] if p.get("format") in ("guid", "uuid") else []):
                yield {**plausible(doc, s), name: v}
    if k == "array":
        for v in variants(doc, s.get("items", {})) if kind(resolve(doc, s.get("items", {}))) == "object" else VALUES[kind(resolve(doc, s.get("items", {})))]:
            yield [v]


def url(path, value=None, op=None):
    """The path with ids that match the declared types (a GUID where a number is expected would not reach the operation)."""
    numbers = {p["name"] for p in (op or {}).get("parameters", []) if p["in"] == "path" and kind(p.get("schema", {})) == "integer"}
    return re.sub(r"\{([^}]+)\}", lambda m: value or ("1" if m.group(1) == "partid" or m.group(1) in numbers else str(uuid.uuid4())), path).replace("*", "x")


@pytest.mark.covers("API.sweep.boundary")
@pytest.mark.parametrize("part", range(4))
def test_boundary_values_in_every_body_and_query_never_fail_with_5xx(own, part):
    admin = own.admin()
    doc = admin.get("/api/v1/swagger.json").json()
    bad, sent, unauthorized = {}, 0, []
    ops = sorted((o for o in operations(admin) if f"{o[0]} {o[1]}" not in ENDS_SESSION), key=lambda o: (o[1], o[0]))[part::4]

    def call(key, what, method, path, **kw):
        nonlocal sent
        sent += 1
        try:
            r = admin.request(method, path, timeout=30, **kw)
        except requests.RequestException as e:
            bad.setdefault(key, []).append((what, repr(e)[:200]))
            return
        if r.status_code == 401 and "is locked because" not in r.text:  # settings given on the command line
            unauthorized.append((key, what))
        if r.status_code >= 500 or re.search(r"\n\s+at [\w.<>]+\(", r.text[:20000]) and "/ServerLog" not in path:
            bad.setdefault(key, []).append((what, r.status_code, r.text[:200]))

    for method, path, op in ops:
        key = f"{method} {path}"
        for value in (EMPTY_ID, "0", "-1", "9223372036854775808", "x" * 2000, "%00"):
            if "{" in path:
                call(key, f"path {value[:20]}", method, url(path, value), **({"json": {}} if method in ("POST", "PUT") else {}))
        for p in op.get("parameters", []):
            if p["in"] == "query":
                for v in VALUES[kind(resolve(doc, p.get("schema", {})))]:
                    if v is not None:
                        call(key, f"query {p['name']}={str(v)[:20]!r}", method, url(path, op=op), params={p["name"]: v if len(str(v)) < 4000 else "x" * 4000},
                             **({"json": {}} if method in ("POST", "PUT") else {}))
        for ctype, content in op.get("requestBody", {}).get("content", {}).items():
            if "json" in ctype:
                for v in variants(doc, content.get("schema", {})):
                    shown = {n: str(x)[:20] for n, x in v.items()} if isinstance(v, dict) else str(v)[:40]
                    call(key, f"body {shown}", method, url(path, op=op), json=v)
    os.environ.get("QA_VERBOSE") and print(part, sent, "requests")
    assert sent > 100
    assert own.proc.poll() is None, "the server ended"
    assert not bad, "\n".join(f"{k}: {len(v)} times, first {v[0]}" for k, v in bad.items())
    # Without a live administrator session the calls above would have proved nothing.
    assert admin.get("/api/Messages").status_code == 200
    assert len(unauthorized) < sent / 20, unauthorized[:20]


@pytest.mark.covers("API.sweep.user_role")
def test_an_ordinary_user_is_refused_by_every_administrator_operation(own):
    admin = own.admin()
    user = admin.create_user("sweepuser", canMarkMessagesRead=True, canDeleteMessages=True)
    assert admin.put(f"/api/admin/users/{user['id']}", json={"mustChangePassword": False}).status_code == 200
    api = Api.login(own, "sweepuser", "Tymczasowe-Haslo-Zielone-2026")
    assert api.get("/api/Messages").status_code == 200
    allowed, checked = [], 0
    for method, path, op in operations(admin):
        if path.lower().startswith(("/api/admin/", "/api/serverlog", "/api/sessions")):
            checked += 1
            r = api.request(method, url(path, op=op), **({"json": {}} if method in ("POST", "PUT") else {}))
            if r.status_code not in (401, 403):
                allowed.append((method, path, r.status_code))
    assert checked >= 70, checked
    assert not allowed, allowed


@pytest.mark.covers("API.sweep.user_role", "PUT /api/admin/users/{id}")
def test_a_changed_role_works_at_once_and_own_operations_stay_available(own):
    """The limit between the two roles, crossed twice while the user stays signed in."""
    admin = own.admin()
    uid = admin.create_user("role-switch")["id"]
    assert admin.put(f"/api/admin/users/{uid}", json={"mustChangePassword": False}).status_code == 200
    user = Api.login(own, "role-switch", "Tymczasowe-Haslo-Zielone-2026")
    for path in ("/api/account/me", "/api/Messages", "/api/account/tokens", "/api/mail/folders", "/api/mail/rules", "/api/exports"):
        assert user.get(path).status_code == 200, path
    assert user.get("/api/admin/users").status_code == 403
    for role, expected in (("Administrator", 200), ("User", 403)):
        r = admin.put(f"/api/admin/users/{uid}", json={"role": role})
        assert r.status_code == 200, r.text
        old = user.get("/api/admin/users").status_code           # the session issued for the other role
        assert old in (401, 403), (role, old)
        assert Api.login(own, "role-switch", "Tymczasowe-Haslo-Zielone-2026").get("/api/admin/users").status_code == expected
