"""Contract tests (stage 10, section 4): frontend <-> backend <-> API document.

1. Every HTTP call the web panel makes (axios.<verb>(...) in ClientApp/src) exists in the live OpenAPI document with the
   same method and path.
2. Every TypeScript model the panel declares for an API type only uses properties the backend actually sends.
3. Every parameterless GET operation returns a body that validates against the schema the document declares for it
   (types, required fields, no undeclared fields: the schemas are generated with additionalProperties=false).
4. The committed inventory (tools/qa/inventory/openapi.json) equals the live document, so the matrix cannot go stale.
"""
import json
import re
from pathlib import Path

import jsonschema
import pytest

pytestmark = pytest.mark.layer("contract")

ROOT = Path(__file__).resolve().parents[3]
CLIENT = ROOT / "Huherko.FakeSmtp" / "ClientApp" / "src"
INVENTORY = Path(__file__).resolve().parents[1] / "inventory" / "openapi.json"


@pytest.fixture(scope="module")
def doc(admin):
    r = admin.get("/api/v1/swagger.json")
    assert r.status_code == 200
    return r.json()


def _regex_for(path: str) -> re.Pattern:
    parts = re.split(r"\{[^}]+\}", path.strip("/").lower())
    return re.compile("^" + "[^/]+".join(re.escape(p) for p in parts) + "$")


CALL = re.compile(r"axios\s*\.\s*(get|post|put|delete|patch)\s*(?:<[^>]*>)?\(\s*([`\"'])(.+?)\2", re.S)


def frontend_calls(with_cast=False):
    for f in sorted(CLIENT.rglob("*.ts")) + sorted(CLIENT.rglob("*.vue")):
        if "node_modules" in f.parts:
            continue
        text = f.read_text(encoding="utf-8")
        for m in CALL.finditer(text):
            url = m.group(3)
            if not url.lstrip("/").startswith("api/"):
                continue
            url = re.sub(r"\$\{[^}]*\}", "{x}", url.split("?")[0].split("${queryString")[0])
            cast = re.match(r"[^;]{0,250}?\.data\s+as\s+(\w+)(\[\])?", text[m.end():m.end() + 300], re.S)
            item = ("/" + url.lstrip("/"), f.relative_to(CLIENT).as_posix(), m.group(1).upper())
            yield (item + ((cast.group(1), bool(cast.group(2))) if cast else (None, False))) if with_cast else item[::-1][::-1]


@pytest.mark.covers("CONTRACT.frontend_calls")
def test_every_call_the_panel_makes_exists_in_the_api_document(doc):
    ops = {}
    for path, item in doc["paths"].items():
        for method in item:
            if method in ("get", "post", "put", "delete", "patch"):
                ops.setdefault(method.upper(), []).append(_regex_for(path))
    calls = list(frontend_calls())
    assert len(calls) >= 40, f"found only {len(calls)} calls: extraction broke"
    missing = []
    for url, src, method in calls:
        if url == "/api/v1/swagger.json":          # the document itself
            continue
        cand = re.sub(r"\{x\}", "{p}", url)
        probe = "/".join(s if not s.startswith("{") else "x" for s in cand.strip("/").split("/")).lower()
        if not any(rx.match(probe) for rx in ops.get(method, [])):
            missing.append(f"{method} {url} ({src})")
    assert not missing, missing


def _ts_models():
    """interface/class name -> set of top-level property names, for declarations in ApiClient/*.ts."""
    out = {}
    for f in sorted((CLIENT / "ApiClient").glob("*.ts")):
        text = f.read_text(encoding="utf-8")
        for m in re.finditer(r"export\s+(?:default\s+)?(?:interface|class)\s+(\w+)\s*(?:extends\s+\w+\s*)?\{", text):
            depth, i = 1, m.end()
            while depth and i < len(text):
                depth += {"{": 1, "}": -1}.get(text[i], 0)
                i += 1
            body, props, lvl, cur = text[m.end():i - 1], set(), 0, ""
            for ch in body:
                lvl += 1 if ch in "{(" else -1 if ch in "})" else 0
                cur += ch
                if ch in ";\n" and lvl == 0:
                    mm = re.match(r"\s*(?:public\s+|readonly\s+)*(\w+)\??\s*:", cur)
                    if mm and "(" not in cur.split(":")[0]:
                        props.add(mm.group(1))
                    cur = ""
            out[m.group(1)] = props
    return out


def response_properties(op, schemas):
    sch = op["responses"].get("200", {}).get("content", {}).get("application/json", {}).get("schema")
    if not sch:
        return None
    is_array = sch.get("type") == "array"
    if is_array:
        sch = sch["items"]
    flat = to_jsonschema(sch, schemas)
    flat = next((x for x in flat.get("anyOf", [flat]) if x.get("type") == "object" or "properties" in x), flat)
    return is_array, set(flat.get("properties", {}))


@pytest.mark.covers("CONTRACT.frontend_models")
def test_typescript_models_match_what_the_endpoints_return(doc):
    """For `axios.get(url)).data as Model` the model's properties must exist in the operation's response schema."""
    schemas, models = doc["components"]["schemas"], _ts_models()
    ops = {}
    for path, item in doc["paths"].items():
        for method, op in item.items():
            if method in ("get", "post", "put", "delete", "patch"):
                ops[(method.upper(), _regex_for(path))] = op
    ops = dict(sorted(ops.items(), key=lambda kv: kv[0][1].pattern.count("[^/]+")))   # literal routes win over {id}
    checked, bad = 0, []
    for url, src, method, cast, arr in frontend_calls(with_cast=True):
        if not cast or cast not in models or not models[cast]:
            continue
        probe = "/".join(s if not s.startswith("{") else "x" for s in url.strip("/").split("/")).lower()
        op = next((o for (m, rx), o in ops.items() if m == method and rx.match(probe)), None)
        rp = response_properties(op, schemas) if op else None
        if not rp:
            continue
        server_arr, server = rp
        server_l = {p.lower() for p in server}
        checked += 1
        if server_arr != arr and "PagedResult" not in str(server):
            bad.append(f"{method} {url} ({src}): panel expects {'an array' if arr else 'an object'} {cast}, API returns {'an array' if server_arr else 'an object'}")
        for p in sorted(models[cast]):
            if p.lower() not in server_l:
                bad.append(f"{cast}.{p} ({src}) is not in the response of {method} {url}")
    assert checked >= 10, f"only {checked} typed calls matched, extraction broke"
    assert not bad, "\n".join(bad)


def to_jsonschema(schema, schemas, depth=0):
    """OpenAPI 3.0 schema -> JSON Schema, refs inlined (the documents are not recursive deeper than a few levels)."""
    if depth > 12:
        return {}
    if "$ref" in schema:
        return to_jsonschema(schemas[schema["$ref"].rsplit("/", 1)[-1]], schemas, depth + 1)
    if "allOf" in schema:                    # inheritance: merge into one object so additionalProperties=false still works
        merged = {"type": "object", "properties": {}, "required": [], "additionalProperties": False}
        for part in schema["allOf"] + [{k: v for k, v in schema.items() if k != "allOf"}]:
            sub = to_jsonschema(part, schemas, depth + 1)
            merged["properties"].update(sub.get("properties", {}))
            merged["required"] += sub.get("required", [])
        if not merged["required"]:
            del merged["required"]
        return {"anyOf": [merged, {"type": "null"}]} if schema.get("nullable") else merged
    s = {k: v for k, v in schema.items() if k not in ("nullable", "description", "example", "format")}
    if "properties" in s:
        s["properties"] = {k: to_jsonschema(v, schemas, depth + 1) for k, v in s["properties"].items()}
    if "items" in s:
        s["items"] = to_jsonschema(s["items"], schemas, depth + 1)
    for key in ("allOf", "anyOf", "oneOf"):
        if key in s:
            s[key] = [to_jsonschema(v, schemas, depth + 1) for v in s[key]]
    if isinstance(s.get("additionalProperties"), dict):
        s["additionalProperties"] = to_jsonschema(s["additionalProperties"], schemas, depth + 1)
    if schema.get("nullable"):
        s = {"anyOf": [s, {"type": "null"}]}
    return s


def get_operations(doc):
    for path, item in doc["paths"].items():
        g = item.get("get")
        if not g or "{" in path or "*" in path:
            continue
        sch = g["responses"].get("200", {}).get("content", {}).get("application/json", {}).get("schema")
        if sch:
            yield path, sch


@pytest.mark.covers("CONTRACT.response_schemas")
def test_responses_validate_against_the_declared_schemas(admin, doc, srv):
    from harness import make_message, send
    send(srv, make_message(subject="contract", text="x"))       # so that lists are not empty
    admin.wait_messages(1)
    schemas = doc["components"]["schemas"]
    checked, failures = 0, []
    for path, sch in get_operations(doc):
        if path.startswith("/api/ServerLog") and path == "/api/ServerLog":
            continue
        r = admin.get(path)
        if r.status_code == 404 or r.status_code == 204:
            continue
        if r.status_code != 200:
            failures.append(f"{path}: HTTP {r.status_code}")
            continue
        if "json" not in r.headers.get("content-type", ""):
            continue
        try:
            jsonschema.validate(r.json(), to_jsonschema(sch, schemas))
            checked += 1
        except jsonschema.ValidationError as e:
            failures.append(f"{path}: {e.message[:200]} at {'/'.join(map(str, e.absolute_path))}")
    assert checked >= 40, f"validated only {checked} responses"
    assert not failures, failures


@pytest.mark.covers("CONTRACT.message_detail_schema")
def test_message_detail_and_summary_validate(admin, doc, srv):
    from harness import make_message, send
    send(srv, make_message(subject="contract detail", text="t", html_body="<b>h</b>",
                           attachments=[("a.bin", b"\x00\x01", "application", "octet-stream")]))
    page = admin.wait_messages(1)
    schemas = doc["components"]["schemas"]
    mid = next((m["id"] for m in page["results"] if m["subject"] == "contract detail"), page["results"][0]["id"])
    d = admin.get(f"/api/Messages/{mid}")
    assert d.status_code == 200
    jsonschema.validate(d.json(), to_jsonschema({"$ref": "#/components/schemas/Message2"}, schemas))
    jsonschema.validate(page, to_jsonschema({"$ref": "#/components/schemas/PagedResultOfMessageSummary"}, schemas))


@pytest.mark.covers("CONTRACT.inventory_current")
def test_committed_inventory_equals_the_live_document(doc):
    committed = json.loads(INVENTORY.read_text(encoding="utf-8"))
    live = {(m.upper(), p) for p, i in doc["paths"].items() for m in i if m in ("get", "post", "put", "delete", "patch")}
    old = {(m.upper(), p) for p, i in committed["paths"].items() for m in i if m in ("get", "post", "put", "delete", "patch")}
    assert live == old, {"added": sorted(live - old), "removed": sorted(old - live)}


# ---------------------------------------------------------------------------------------------------------------------
# Limits and refusals of the contract (stage 11)
@pytest.fixture(scope="module")
def blank():
    """An instance nobody has used: every list is empty."""
    from harness import Server
    s = Server().start()
    yield s.admin()
    s.cleanup()


@pytest.mark.covers("CONTRACT.frontend_calls", "CONTRACT.frontend_models", "CONTRACT.response_schemas")
def test_every_list_the_panel_reads_is_valid_on_an_empty_instance(blank, doc):
    """The panel calls .map/.length on these answers without a check, so an empty list must be [] and never null."""
    schemas = doc["components"]["schemas"]
    panel = {url.lower() for url, _, method in frontend_calls() if method == "GET"}
    checked = 0
    for path, sch in get_operations(doc):
        if path.lower() not in panel:
            continue
        r = blank.get(path)
        if r.status_code in (204, 404) or "json" not in r.headers.get("content-type", ""):
            continue
        assert r.status_code == 200, (path, r.status_code)
        body = r.json()
        jsonschema.validate(body, to_jsonschema(sch, schemas))
        if sch.get("type") == "array":
            assert isinstance(body, list), (path, body)
        elif isinstance(body, dict) and "results" in body:
            assert body["results"] == [] and body["rowCount"] == 0, (path, body)
        checked += 1
    assert checked >= 15, f"only {checked} answers compared: extraction broke"


@pytest.mark.covers("CONTRACT.message_detail_schema")
def test_detail_of_an_unknown_and_of_an_empty_message(admin, srv, doc):
    r = admin.get("/api/Messages/11111111-2222-3333-4444-555555555555")
    assert r.status_code == 404 and "stack" not in r.text.lower()
    assert admin.get("/api/Messages/not-a-guid").status_code in (400, 404)
    admin.delete_all_messages()
    with srv.smtp() as c:                                        # no header, no body, no sender: the smallest message
        c.sendmail("", ["empty@example.com"], b"\r\n")
    mid = admin.wait_messages(1)["results"][0]["id"]
    detail = admin.get(f"/api/Messages/{mid}")
    assert detail.status_code == 200
    jsonschema.validate(detail.json(), to_jsonschema({"$ref": "#/components/schemas/Message2"}, doc["components"]["schemas"]))


@pytest.mark.covers("CONTRACT.inventory_current")
def test_methods_missing_from_the_document_are_refused(admin, doc):
    """The inventory is only complete when the application answers nothing that the document leaves out."""
    documented = {(m.upper(), _regex_for(p).pattern) for p, i in doc["paths"].items() for m in i}
    answered = []
    for path in doc["paths"]:
        if "*" in path:
            continue
        probe = re.sub(r"\{[^}]+\}", "11111111-2222-3333-4444-555555555555", path)
        matching = [m for m, rx in documented if re.match(rx, probe.strip("/").lower())]
        for method in {"GET", "POST", "PUT", "DELETE", "PATCH"} - set(matching):
            code = admin.request(method, probe, json={} if method != "GET" else None, timeout=30).status_code
            if code not in (404, 405):
                answered.append((method, path, code))
    assert not answered, answered
    assert admin.get("/api/no-such-operation").status_code == 404


def test_descriptions_in_the_api_document_are_english(doc):
    """They are shown in Swagger and in the API browser; the source is the /// comments of the controllers and models."""
    polish = re.compile(r"[ąćęłńóśźżĄĆĘŁŃÓŚŹŻ]|\b(albo|oraz|tylko|jest|nie|dla|przez|bez|konta|panelu|liczba|zgoda|adresy|wynik|opcje|czy)\b", re.I)
    found = []

    def walk(node, path):
        if isinstance(node, dict):
            for key, value in node.items():
                if key in ("summary", "description") and isinstance(value, str) and polish.search(value):
                    found.append((path, value[:80]))
                walk(value, f"{path}/{key}")
        elif isinstance(node, list):
            for i, value in enumerate(node):
                walk(value, f"{path}/{i}")

    walk(doc, "")
    assert not found, found
