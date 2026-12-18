"""QA-003: listing one page must cost O(page size), not O(mailbox size)."""
import statistics
import sys
import time
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "perf"))
import smtp_load  # noqa: E402

pytestmark = pytest.mark.layer("regression")


def median_list_ms(api, **params):
    times = []
    for _ in range(7):
        t = time.perf_counter()
        r = api.get("/api/Messages", params={"pageSize": 50, **params})
        assert r.status_code == 200
        times.append((time.perf_counter() - t) * 1000)
    return statistics.median(times)


@pytest.mark.covers("GET /api/Messages", "BUG.QA-003", "PERF.list_scaling")
def test_qa003_list_latency_does_not_grow_with_mailbox_size(srv, clean):
    smtp_load.run("127.0.0.1", srv.smtp_port, 10, 50, 1, None, run_id="small")
    clean.wait_messages(500)
    small = median_list_ms(clean)
    smtp_load.run("127.0.0.1", srv.smtp_port, 20, 600, 1, None, run_id="large")
    total = clean.wait_messages(12500, timeout=180)["rowCount"]
    assert total >= 12500
    large = median_list_ms(clean)
    # COUNT and ORDER BY still touch every row (no index on ReceivedDate, finding QA-004), but nothing is materialised
    # any more: before the fix 12,500 messages cost about 170 ms, after it about 75 ms on the reference machine.
    assert large < max(6 * small, 100), f"list of 50 took {small:.0f} ms with 500 messages but {large:.0f} ms with {total}"
    assert median_list_ms(clean, searchTerms="LOAD small") < 400  # filtered list stays interactive too
