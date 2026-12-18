"""Regenerate inventory/openapi.json from a running instance of the current build (run after adding or changing endpoints).

  FAKESMTP_APP=out/app/Huherko.FakeSmtp.dll python3 tools/qa/inventory/regen.py
"""
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from harness import Server  # noqa: E402

s = Server().start()
try:
    doc = s.admin().get("/api/v1/swagger.json").json()
    doc["servers"] = [{"url": "http://127.0.0.1:5100"}]
    Path(__file__).with_name("openapi.json").write_text(json.dumps(doc, separators=(",", ":"), ensure_ascii=True))
    print("operations:", sum(1 for i in doc["paths"].values() for m in i if m in ("get", "post", "put", "delete", "patch")))
finally:
    s.cleanup()
