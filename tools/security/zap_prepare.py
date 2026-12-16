#!/usr/bin/env python3
"""Prepares the authenticated ZAP API scan: creates a plain test user, an API token for it and downloads the OpenAPI document
(visible only to signed-in users). Loopback only, synthetic user. Writes the token to --token-file (never to the log)."""
import argparse
import json
import sys
import uuid
from urllib.parse import urlparse

from pentest import Session, wait_for


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--base", required=True)
    ap.add_argument("--admin", required=True)
    ap.add_argument("--admin-password", required=True)
    ap.add_argument("--token-file", required=True)
    ap.add_argument("--openapi-out", required=True)
    a = ap.parse_args()
    if urlparse(a.base).hostname not in ("127.0.0.1", "localhost", "::1"):
        print("Refusing a non-loopback target", file=sys.stderr)
        return 2
    if not wait_for(a.base):
        print("instance not reachable", file=sys.stderr)
        return 2
    admin = Session(a.base)
    if admin.login(a.admin, a.admin_password)[0] != 200:
        print("admin login failed", file=sys.stderr)
        return 2
    pw = "Zap-" + uuid.uuid4().hex[:12] + "-Aa1!"
    st, user = admin.json("POST", "/api/admin/users", {"userName": "zapuserx", "displayName": "zap", "role": "User", "password": pw, "confirmPassword": pw,
                                                       "canMarkMessagesRead": True, "canDeleteMessages": True})
    if st not in (200, 201) or not user:
        print("cannot create the ZAP user", st, file=sys.stderr)
        return 2
    admin.json("PUT", f"/api/admin/users/{user['id']}", {"mustChangePassword": False})
    zap = Session(a.base)
    if zap.login("zapuserx", pw)[0] != 200:
        print("zap user login failed", file=sys.stderr)
        return 2
    st, created = zap.json("POST", "/api/account/tokens", {"name": "zap", "expiresInDays": 1})
    if st != 200 or not created or not created.get("value"):
        print("cannot create the API token", st, file=sys.stderr)
        return 2
    token = created["value"]
    anon = Session(a.base)
    st, _, body = anon.request("GET", "/api/v1/swagger.json", headers={"Authorization": "Bearer " + token}, browser=False)
    if st != 200:
        print("cannot download the OpenAPI document", st, file=sys.stderr)
        return 2
    doc = json.loads(body)
    doc["servers"] = [{"url": a.base}]
    doc["host"] = urlparse(a.base).netloc
    doc["schemes"] = ["http"]
    doc.pop("basePath", None)
    with open(a.openapi_out, "w", encoding="utf-8") as f:
        json.dump(doc, f)
    with open(a.token_file, "w", encoding="utf-8") as f:
        f.write(token)
    print("ZAP preparation done: %d paths in the OpenAPI document" % len(doc.get("paths", {})))
    return 0


if __name__ == "__main__":
    sys.exit(main())
