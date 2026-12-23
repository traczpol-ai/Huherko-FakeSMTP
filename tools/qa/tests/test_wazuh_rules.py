"""The rules in deploy/wazuh, run by a real Wazuh 4 manager on files written by the running application (ADR-093).

QA_WAZUH_IMAGE  Docker image of the manager (CI: wazuh/wazuh-manager pinned by digest). Only wazuh-db and wazuh-analysisd run.
QA_WAZUH_RUN    instead of Docker: a command that gets a shell script on its command line and runs it where Wazuh is installed;
                {dir} is replaced by the folder with the rules and the events, which the script sees as /qa.
"""
import json
import os
import re
import shlex
import shutil
import subprocess
from pathlib import Path

import pytest

from harness import Server, make_message, send
from test_file_logs import FAST, events, folder, login_attempt, wait_event

IMAGE, RUN = os.environ.get("QA_WAZUH_IMAGE"), os.environ.get("QA_WAZUH_RUN")
pytestmark = [pytest.mark.layer("config"), pytest.mark.skipif(not (IMAGE or RUN), reason="needs a Wazuh manager (QA_WAZUH_IMAGE)")]
RULES = Path(__file__).resolve().parents[3] / "deploy" / "wazuh" / "fakesmtp_rules.xml"

SCRIPT = """
cd /var/ossec
# The image keeps the first contents of its volumes in data_tmp; its own start script, which does not run here, copies them.
[ -f etc/internal_options.conf ] || cp -a data_tmp/permanent/var/ossec/. data_tmp/exclusion/var/ossec/. .
cp /qa/fakesmtp_rules.xml etc/rules/ && chown wazuh:wazuh etc/rules/fakesmtp_rules.xml
bin/wazuh-analysisd -t || { echo RULES-REFUSED; exit 3; }
bin/wazuh-db; bin/wazuh-analysisd
for i in $(seq 60); do [ -S queue/sockets/logtest ] && break; sleep 1; done; sleep 1
bin/wazuh-logtest < /qa/events.json 2>&1
"""


def logtest(tmp_path, sample) -> list[tuple[str, int, str]]:
    """Rule id, level and description for every event, in the order of the events."""
    shutil.copy(RULES, tmp_path)
    (tmp_path / "events.json").write_text("".join(json.dumps(e, ensure_ascii=False) + "\n" for e in sample), "utf-8")
    if RUN:
        command = [part.replace("{dir}", str(tmp_path)) for part in shlex.split(RUN)] + [SCRIPT]
    else:
        command = ["docker", "run", "--rm", "--entrypoint", "bash", "-v", f"{tmp_path}:/qa:ro", IMAGE, "-c", SCRIPT]
    out = subprocess.run(command, capture_output=True, text=True, timeout=600)
    parts = re.split(r"\*\*Phase 1", out.stdout)[1:]
    assert "RULES-REFUSED" not in out.stdout and len(parts) == len(sample), out.stdout[-3000:] + out.stderr[-2000:]
    result = []
    for part in parts:
        rule = part.split("**Phase 3", 1)[1]
        result.append((re.search(r"\n\tid: '(\d+)'", rule)[1], int(re.search(r"\n\tlevel: '(\d+)'", rule)[1]), re.search(r"\n\tdescription: '(.*)'", rule)[1]))
    return result


@pytest.mark.covers("CONFIG.wazuh_rules")
def test_rules_raise_the_expected_alerts_for_real_events(tmp_path):
    s = Server(extra_args=["--filelog"], env=FAST).start()
    try:
        a = s.admin()
        for _ in range(9):
            login_attempt(s, "nobody", "x")
        a.create_user("jan")
        send(s, make_message(subject="Zażółć"))
        m = a.wait_messages(1)["results"][0]
        a.get(f"/api/Messages/{m['id']}/source")
        assert a.post("/api/Server", json={"numberOfSessionsToKeep": 77}).status_code == 200      # last: it restarts the listeners
        wait_event(s, "audit", event_action="settings.updated")
        wait_event(s, "read", event_action="message.read.view")
        wait_event(s, "smtp-session", event_action="smtp.session.completed")
        audit, read, session = events(s, "audit"), events(s, "read"), events(s, "smtp-session")
        assert folder(s).is_dir()
    finally:
        s.cleanup()

    # Events that are hard to cause on purpose have the same shape as the real ones.
    def like(event, **changes):
        return {**event, **changes}
    base = audit[-1]
    made = {
        "117112": like(base, event_action="auth.lockout", srcip="192.0.2.9"),
        "117121": like(base, event_action="user.admin_recovered", target_name="rescue"),
        "117131": like(base, event_action="export.created"),
        "117140": {**{k: base[k] for k in ("timestamp", "hostname", "product")}, "log_type": "csp", "severity": "warning", "event_action": "csp.violation", "message": "x"},
        "117141": {**{k: base[k] for k in ("timestamp", "hostname", "product")}, "log_type": "server", "severity": "error", "event_action": "server.log", "logger": "A.B", "message": "x"},
        "117142": like(base, event_action="file_log.disabled"),
    }
    sample = [*audit, *read, *session, *made.values()]
    rules = logtest(tmp_path, sample)

    by_action = {}
    for event, rule in zip(sample, rules):
        by_action.setdefault(event["event_action"], []).append(rule)
        assert rule[0].startswith("1171"), (event, rule)            # every event is recognised
    failed = [r[0] for r in by_action["auth.login.failed"]]
    assert failed.count("117113") == 1 and set(failed) == {"117111", "117113"}, failed       # brute force: once
    assert by_action["auth.login.succeeded"][0][0] == "117110"
    assert by_action["user.created"][-1][0] == "117120" and "jan" in by_action["user.created"][-1][2]
    assert by_action["settings.updated"][0][0] == "117122"
    assert by_action["message.read.view"][0][0] == "117130"
    assert by_action["smtp.session.completed"][0][:2] == ("117100", 0)          # ordinary traffic gives no alert
    assert [r[0] for r in rules[-len(made):]] == list(made)
