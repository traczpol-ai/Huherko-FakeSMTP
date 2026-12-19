import json
import os
import sys
import time
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).parent))
from harness import Server  # noqa: E402

RESULTS = []


def pytest_configure(config):
    config.addinivalue_line("markers", "covers(*features): functional ids this test exercises (coverage matrix)")
    config.addinivalue_line("markers", "layer(name): api | smtp | e2e | regression | recovery")


def pytest_collection_modifyitems(config, items):
    """QA_SHUFFLE_SEED=<n> runs the tests in a seeded random order (flaky/order-dependence detection, tools/qa/flaky.py)."""
    seed = os.environ.get("QA_SHUFFLE_SEED")
    if seed:
        import random
        random.Random(int(seed)).shuffle(items)


@pytest.fixture(scope="session")
def srv():
    s = Server().start()
    yield s
    s.cleanup()


@pytest.fixture(scope="session")
def admin(srv):
    return srv.admin()


@pytest.fixture()
def clean(admin):
    """Empty mailbox before the test."""
    admin.delete_all_messages()
    return admin


@pytest.hookimpl(hookwrapper=True)
def pytest_runtest_makereport(item, call):
    out = yield
    rep = out.get_result()
    if rep.when == "call" or (rep.when == "setup" and rep.outcome != "passed"):
        covers = []
        for m in item.iter_markers("covers"):
            covers += list(m.args)
        layer = next((m.args[0] for m in item.iter_markers("layer")), "api")
        status = {"passed": "PASS", "failed": "FAIL", "skipped": "SKIPPED"}[rep.outcome]
        reason = ""
        if rep.outcome == "skipped":
            reason = str(rep.longrepr[-1]) if rep.longrepr else ""
            if "INCOMPLETE" in reason:
                status = "INCOMPLETE"
        elif rep.outcome == "failed":
            reason = rep.longreprtext[-1500:]
        RESULTS.append({"id": item.nodeid, "status": status, "covers": covers, "layer": layer,
                        "duration": round(rep.duration, 3), "detail": reason})


def pytest_sessionfinish(session, exitstatus):
    path = os.environ.get("QA_RESULTS", str(Path(__file__).parent / "results.json"))
    Path(path).write_text(json.dumps(RESULTS, indent=1, ensure_ascii=False))
