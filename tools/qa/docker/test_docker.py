"""Container tests (stage 10, section 5B): the published Linux image, started fresh in Docker.

Needs a Docker daemon and the image named by QA_IMAGE (the workflow builds it from Dockerfile.linux). Each test uses its own
container and volume with a unique name and removes both. Nothing touches anything outside Docker; ports are published on
127.0.0.1 only.

  QA_IMAGE=huherko-fakesmtp:qa python3 -m pytest tools/qa/docker -q

Covers: fresh installation (empty volume, first start, HEALTHCHECK turns healthy, first administrator through /setup),
mail delivery through the mapped SMTP port, restart with the same volume, crash recovery (docker kill = SIGKILL after
acknowledged mail), configuration through ServerOptions__ environment variables, unprivileged user, read-only root file system.
"""
import os
import smtplib
import subprocess
import sys
import time
import uuid
from email.message import EmailMessage
from pathlib import Path

import pytest
import requests

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from harness import Api, free_port  # noqa: E402

IMAGE = os.environ.get("QA_IMAGE", "")
pytestmark = [pytest.mark.layer("docker"), pytest.mark.skipif(not IMAGE, reason="INCOMPLETE: QA_IMAGE is not set (no image to test)")]


def docker(*args, check=True, timeout=120):
    r = subprocess.run(["docker", *args], capture_output=True, text=True, timeout=timeout)
    if check and r.returncode:
        raise RuntimeError(f"docker {' '.join(args)}: {r.stderr.strip()[:400]}")
    return r.stdout.strip()


class Box:
    def __init__(self, env=None, read_only=False):
        self.name = "qa-" + uuid.uuid4().hex[:10]
        self.volume = self.name + "-data"
        self.http, self.smtp = free_port(), free_port()
        self.env = env or {}
        self.read_only = read_only
        self.base = f"http://127.0.0.1:{self.http}"
        docker("volume", "create", self.volume)

    def run(self):
        args = ["run", "-d", "--name", self.name, "-p", f"127.0.0.1:{self.http}:8080", "-p", f"127.0.0.1:{self.smtp}:2525",
                "-v", f"{self.volume}:/fakesmtp"]
        if self.read_only:
            args += ["--read-only", "--tmpfs", "/tmp"]
        for k, v in self.env.items():
            args += ["-e", f"{k}={v}"]
        docker(*args, IMAGE)
        return self

    def wait_healthy(self, timeout=120):
        deadline = time.time() + timeout
        status = ""
        while time.time() < deadline:
            status = docker("inspect", "-f", "{{.State.Health.Status}}", self.name)
            if status == "healthy":
                return
            if docker("inspect", "-f", "{{.State.Running}}", self.name) != "true":
                raise AssertionError("container exited:\n" + docker("logs", "--tail", "40", self.name, check=False))
            time.sleep(2)
        raise AssertionError(f"not healthy after {timeout} s (last {status}):\n" + docker("logs", "--tail", "40", self.name, check=False))

    def api(self) -> Api:
        class S:  # harness.Api.login only needs .base
            base = self.base
        self.bootstrap("dockeradmin", "Docker-Admin-Pass-2026!")
        return Api.login(S, "dockeradmin", "Docker-Admin-Pass-2026!")

    def bootstrap(self, user, password):
        """First administrator. Docker's port mapping makes the browser a remote client for the app, so (by design) the
        form needs the one-time token from the file named on the page; the test reads it from the container."""
        import html as _html
        import re
        s = requests.Session()
        page = s.get(self.base + "/setup").text
        if 'name="__RequestVerificationToken"' not in page:
            return                                    # bootstrap already closed (container restarted with the same volume)
        csrf = _html.unescape(re.search(r'name="__RequestVerificationToken" value="([^"]+)"', page).group(1))
        path = _html.unescape(re.search(r"file <code>([^<]+)</code>", page).group(1))
        token = docker("exec", self.name, "cat", path).strip()
        r = s.post(self.base + "/setup", data={"__RequestVerificationToken": csrf, "login": user, "password": password,
                                               "confirmPassword": password, "token": token})
        assert r.status_code == 200, f"setup: {r.status_code} {r.text[:300]}"

    def send(self, subject):
        m = EmailMessage(); m["From"] = "d@a.test"; m["To"] = "d@b.test"; m["Subject"] = subject; m.set_content("docker " + subject)
        with smtplib.SMTP("127.0.0.1", self.smtp, timeout=20) as c:
            c.send_message(m)

    def remove(self):
        docker("rm", "-f", self.name, check=False)
        docker("volume", "rm", "-f", self.volume, check=False)


@pytest.fixture()
def box():
    boxes = []

    def make(**kw):
        b = Box(**kw); boxes.append(b); return b
    yield make
    for b in boxes:
        b.remove()


@pytest.mark.covers("DOCKER.fresh_install")
def test_fresh_installation_becomes_healthy_and_accepts_the_first_administrator(box):
    b = box().run(); b.wait_healthy()
    r = requests.get(b.base + "/api/health", timeout=10)
    assert r.status_code == 200 and r.json()["status"] == "ok", r.text
    a = b.api()
    assert a.get("/api/Messages").status_code == 200
    assert docker("exec", b.name, "id", "-u") != "0", "the process runs as root"


@pytest.mark.covers("DOCKER.delivery", "DOCKER.restart_keeps_data")
def test_mail_is_delivered_and_survives_a_container_restart(box):
    b = box().run(); b.wait_healthy()
    a = b.api()
    for i in range(5):
        b.send(f"docker-keep-{i}")
    a.wait_messages(5)
    docker("restart", b.name); b.wait_healthy()
    assert b.api().messages()["rowCount"] == 5


@pytest.mark.covers("DOCKER.crash_recovery")
def test_sigkill_after_acknowledged_mail_loses_nothing(box):
    b = box().run(); b.wait_healthy()
    b.api()
    acked = []
    for i in range(30):
        b.send(f"docker-crash-{i}"); acked.append(f"docker-crash-{i}")
    docker("kill", b.name)
    docker("start", b.name); b.wait_healthy()
    subjects = {m["subject"] for m in b.api().messages(pageSize=100)["results"]}
    assert set(acked) <= subjects, sorted(set(acked) - subjects)


@pytest.mark.covers("DOCKER.configuration")
def test_environment_variables_configure_the_instance(box):
    b = box(env={"SERVEROPTIONS__NUMBEROFMESSAGESTOKEEP": "3"}).run(); b.wait_healthy()
    a = b.api()
    for i in range(7):
        b.send(f"docker-cfg-{i}")
    deadline = time.time() + 30
    while time.time() < deadline and a.messages()["rowCount"] != 3:
        time.sleep(1)
    assert a.messages()["rowCount"] == 3


@pytest.mark.covers("DOCKER.read_only_root")
def test_runs_with_a_read_only_root_filesystem(box):
    b = box(read_only=True).run(); b.wait_healthy()
    b.send("docker-ro")
    assert b.api().wait_messages(1)["results"][0]["subject"] == "docker-ro"
