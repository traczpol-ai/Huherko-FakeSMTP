"""Stage 8 fixtures. Reuses the stage 7 black-box harness (tools/qa/harness.py): every test starts its own isolated, loopback-only instance."""
import json
import os
import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "qa"))
from harness import Api, Server  # noqa: E402

RESULTS = []
METRICS = {}


def evidence(key, text):
    """Facts measured by a test (counts, limits, durations) end up in the results file and in the report."""
    METRICS[key] = text
PW = "Stage8-Synthetic-Pass-2026!"


def pytest_configure(config):
    config.addinivalue_line("markers", "area(name): audit area (authz, session, smtp, integrity, resilience, ui, ratelimit, fuzz)")


def make_user(admin, name, rcpt=None, **flags):
    u = admin.create_user(name, PW, canMarkMessagesRead=True, canDeleteMessages=True, **flags)
    admin.put(f"/api/admin/users/{u['id']}", json={"mustChangePassword": False})
    if rcpt:
        v = admin.get(f"/api/admin/users/{u['id']}/access-rules").json()
        r = admin.put(f"/api/admin/users/{u['id']}/access-rules", json={"expectedVersion": v.get("version"),
                      "rules": [{"type": "RECIPIENT_EMAIL", "value": rcpt}]})
        assert r.status_code < 300, r.text
    return u


@pytest.fixture(scope="module")
def world():
    """Administrator, User-A (sees a@s8.test) and User-B (sees b@s8.test) on one isolated instance."""
    # The shared instance runs without API rate limits: these tests hammer one account and one address on purpose.
    # The limiter itself is covered by two dedicated tests that start their own instances (defaults / low limits).
    s = Server(env={"SERVEROPTIONS__APIRATELIMITPERMINUTE": "0", "SERVEROPTIONS__APIANONYMOUSRATELIMITPERMINUTE": "0"}).start()
    admin = s.admin()
    ua = make_user(admin, "user-a", "a@s8.test")
    ub = make_user(admin, "user-b", "b@s8.test")
    w = type("World", (), {})()
    w.srv, w.admin, w.ua, w.ub = s, admin, ua, ub
    w.a = Api.login(s, "user-a", PW)
    w.b = Api.login(s, "user-b", PW)
    yield w
    s.cleanup()


@pytest.hookimpl(hookwrapper=True)
def pytest_runtest_makereport(item, call):
    out = yield
    rep = out.get_result()
    if rep.when == "call" or (rep.when == "setup" and rep.outcome != "passed"):
        area = next((m.args[0] for m in item.iter_markers("area")), "misc")
        status = {"passed": "PASS", "failed": "FAIL", "skipped": "SKIPPED"}[rep.outcome]
        detail = ""
        if rep.outcome == "skipped":
            detail = str(rep.longrepr[-1]) if rep.longrepr else ""
            if "INCOMPLETE" in detail:
                status = "INCOMPLETE"
        elif rep.outcome == "failed":
            detail = rep.longreprtext[-1500:]
        RESULTS.append({"id": item.nodeid.split("::", 1)[-1], "area": area, "status": status, "seconds": round(rep.duration, 2),
                        "detail": detail, "evidence": getattr(item, "evidence", "")})


def pytest_sessionfinish(session, exitstatus):
    Path(os.environ.get("S8_RESULTS", str(Path(__file__).parent / "results.json"))).write_text(json.dumps({"results": RESULTS, "metrics": METRICS}, indent=1, ensure_ascii=False))
