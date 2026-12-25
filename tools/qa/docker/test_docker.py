"""Container tests (stage 10, section 5B): the published Linux image, started fresh in Docker.

Needs a Docker daemon and the image named by QA_IMAGE (the workflow builds it from Dockerfile.linux). Each test uses its own
container and volume with a unique name and removes both. Nothing touches anything outside Docker; ports are published on
127.0.0.1 only.

  QA_IMAGE=huherko-fakesmtp:qa python3 -m pytest tools/qa/docker -q

Covers: fresh installation (empty volume, first start, HEALTHCHECK turns healthy, first administrator through /setup),
mail delivery through the mapped SMTP port, restart with the same volume, crash recovery (docker kill = SIGKILL after
acknowledged mail), configuration through ServerOptions__ environment variables, unprivileged user, read-only root file system,
encrypted session keys with the certificate in a volume of its own.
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
    def __init__(self, env=None, read_only=False, options=()):
        self.name = "qa-" + uuid.uuid4().hex[:10]
        self.volume, self.keys = self.name + "-data", self.name + "-keys"
        self.http, self.smtp = free_port(), free_port()
        # Most tests create their own administrator on /setup; the shipped default has its own test below.
        self.env = {"SERVEROPTIONS__CREATEINITIALADMINISTRATOR": "false", **(env or {})}
        self.read_only = read_only
        self.options = list(options)
        self.base = f"http://127.0.0.1:{self.http}"
        docker("volume", "create", self.volume)
        docker("volume", "create", self.keys)

    def run(self):
        args = ["run", "-d", "--name", self.name, "-p", f"127.0.0.1:{self.http}:8080", "-p", f"127.0.0.1:{self.smtp}:2525",
                "-v", f"{self.volume}:/fakesmtp", "-v", f"{self.keys}:/fakesmtp-keys"]
        if self.read_only:
            args += ["--read-only", "--tmpfs", "/tmp"]
        for k, v in self.env.items():
            args += ["-e", f"{k}={v}"]
        docker(*args, *self.options, IMAGE)
        return self

    def wait_exit(self, timeout=60):
        """(exit code, log) of a container that must not keep running."""
        deadline = time.time() + timeout
        while time.time() < deadline:
            running, code = docker("inspect", "-f", "{{.State.Running}} {{.State.ExitCode}}", self.name).split()
            if running == "false":
                return int(code), self.logs()
            time.sleep(1)
        raise AssertionError("the container still runs:\n" + self.logs())

    def logs(self):
        r = subprocess.run(["docker", "logs", self.name], capture_output=True, text=True, timeout=60)
        return r.stdout + r.stderr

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
        docker("volume", "rm", "-f", self.volume, self.keys, check=False)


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


@pytest.mark.covers("DOCKER.fresh_install")
def test_the_image_creates_the_administrator_with_a_one_time_password(box):
    """ADR-097: no setting changed, so the account must exist after the first start and its password only in a protected file."""
    b = box()
    b.env = {}
    b.run(); b.wait_healthy()
    path = "/fakesmtp/HuherkoFakeSMTP/initial-admin-password.txt"
    password = docker("exec", b.name, "cat", path)
    assert docker("exec", b.name, "stat", "-c", "%a", path) == "600"
    assert path in b.logs() and password not in b.logs()
    assert requests.get(b.base + "/setup", timeout=20).status_code == 404
    docker("restart", b.name); b.wait_healthy()
    assert docker("exec", b.name, "cat", path) == password, "a restart must not change the password"
    a = Api.login(b, "admin", password)
    assert a.get("/api/Messages").status_code == 403, "the one-time password must only allow the change of the password"
    r = a.post("/api/account/change-password", json={"currentPassword": password, "newPassword": "Docker-Own-Pass-2026!",
                                                     "confirmPassword": "Docker-Own-Pass-2026!"})
    assert r.status_code == 200, r.text
    assert Api.login(b, "admin", "Docker-Own-Pass-2026!").get("/api/Messages").status_code == 200
    assert subprocess.run(["docker", "exec", b.name, "test", "-e", path], timeout=60).returncode == 1, "the file has to be deleted"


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


# ---------------------------------------------------------------------------------------------------------------------
# Refused and limiting cases of the container itself (stage 11): the mapped port, the volume, the environment, the read-only root
@pytest.mark.covers("DOCKER.fresh_install")
def test_setup_through_the_mapped_port_is_refused_without_the_token_from_the_volume(box):
    """Docker makes every browser a remote client, so knowing the address must not be enough to become the administrator."""
    import html
    import re
    b = box().run(); b.wait_healthy()
    for token in ("", "wrong-token"):
        s = requests.Session()
        page = s.get(b.base + "/setup", timeout=20).text
        csrf = html.unescape(re.search(r'name="__RequestVerificationToken" value="([^"]+)"', page).group(1))
        s.post(b.base + "/setup", timeout=20, data={"__RequestVerificationToken": csrf, "login": "intruder", "password": "Docker-Intruder-2026!",
                                                     "confirmPassword": "Docker-Intruder-2026!", "token": token})
        with pytest.raises(AssertionError, match="login intruder: 40"):
            Api.login(b, "intruder", "Docker-Intruder-2026!")
    assert requests.get(b.base + "/api/Messages", timeout=20).status_code == 401
    assert b.api().get("/api/Messages").status_code == 200, "the refused attempts must not close the setup"


@pytest.mark.covers("DOCKER.delivery")
def test_delivery_at_the_size_limit_and_over_it_through_the_mapped_port(box):
    b = box(env={"SERVEROPTIONS__MAXMESSAGESIZE": "300000"}).run(); b.wait_healthy()
    a = b.api()

    def deliver(subject, size):
        line = "x" * 98 + "\r\n"
        with smtplib.SMTP("127.0.0.1", b.smtp, timeout=60) as c:
            c.sendmail("d@a.test", ["d@b.test"], f"Subject: {subject}\r\n\r\n" + line * (size // 100))
    deliver("docker-below-limit", 290_000)
    with pytest.raises((smtplib.SMTPException, OSError)):
        deliver("docker-over-limit", 400_000)
    b.send("docker-after-refusal")
    subjects = {m["subject"] for m in a.wait_messages(2)["results"]}
    assert subjects == {"docker-below-limit", "docker-after-refusal"}


@pytest.mark.covers("DOCKER.restart_keeps_data")
def test_deleted_mail_stays_deleted_and_a_new_volume_is_empty(box):
    """Restarted twice, the second time with an empty mailbox; the data belong to the volume, not to the image or the container."""
    b = box().run(); b.wait_healthy()
    a = b.api()
    b.send("docker-delete-me")
    mid = a.wait_messages(1)["results"][0]["id"]
    assert a.delete(f"/api/Messages/{mid}").status_code == 200
    for _ in range(2):
        docker("restart", b.name); b.wait_healthy()
        a = b.api()
        assert a.messages()["rowCount"] == 0 and a.get(f"/api/Messages/{mid}").status_code == 404
    other = box().run(); other.wait_healthy()
    with pytest.raises(AssertionError, match="login dockeradmin: 40"):
        Api.login(other, "dockeradmin", "Docker-Admin-Pass-2026!")


@pytest.mark.covers("DOCKER.crash_recovery")
def test_sigkill_during_a_transfer_leaves_no_partial_message(box):
    import socket
    b = box().run(); b.wait_healthy()
    b.api()
    b.send("docker-complete")
    c = socket.create_connection(("127.0.0.1", b.smtp), timeout=20)
    f = c.makefile("rwb")
    f.readline()
    for cmd in (b"EHLO x\r\n", b"MAIL FROM:<a@example.com>\r\n", b"RCPT TO:<b@example.com>\r\n", b"DATA\r\n"):
        f.write(cmd); f.flush()
        while f.readline()[3:4] == b"-":
            pass
    f.write(b"Subject: docker-partial\r\n\r\nhalf of the message"); f.flush()
    docker("kill", b.name)
    c.close()
    docker("start", b.name); b.wait_healthy()
    a = b.api()
    assert [m["subject"] for m in a.messages()["results"]] == ["docker-complete"]
    assert a.post("/api/admin/diagnostics/integrity-check").status_code == 200


@pytest.mark.covers("DOCKER.configuration")
def test_an_invalid_environment_variable_stops_the_container_and_names_the_option(box):
    code, log = box(env={"SERVEROPTIONS__NUMBEROFMESSAGESTOKEEP": "many"}).run().wait_exit()
    assert code != 0 and "NumberOfMessagesToKeep".lower() in log.lower(), log[-1500:]


@pytest.mark.covers("DOCKER.configuration")
def test_zero_means_no_limit_for_messages(box):
    b = box(env={"SERVEROPTIONS__NUMBEROFMESSAGESTOKEEP": "0"}).run(); b.wait_healthy()
    a = b.api()
    for i in range(12):
        b.send(f"docker-zero-{i}")
    a.wait_messages(12)
    assert a.get("/api/Server").json()["numberOfMessagesToKeep"] == 0


@pytest.mark.covers("DOCKER.read_only_root")
def test_read_only_root_refuses_writes_outside_the_volume_and_large_mail_still_fits(box):
    b = box(read_only=True).run(); b.wait_healthy()
    for path in ("/qa-write", "/app/qa-write", "/usr/qa-write"):
        r = subprocess.run(["docker", "exec", b.name, "sh", "-c", f"echo x > {path}"], capture_output=True, text=True, timeout=60)
        assert r.returncode != 0, f"{path} is writable"
    a = b.api()
    m = EmailMessage(); m["From"] = "d@a.test"; m["To"] = "d@b.test"; m["Subject"] = "docker-ro-large"; m.set_content("large")
    m.add_attachment(b"\x01\x02" * 4_000_000, maintype="application", subtype="octet-stream", filename="large.bin")
    with smtplib.SMTP("127.0.0.1", b.smtp, timeout=60) as c:
        c.send_message(m)
    mid = a.wait_messages(1, timeout=60)["results"][0]["id"]
    part = a.get(f"/api/Messages/{mid}/attachments").json()[0]["partId"]
    assert a.get(f"/api/Messages/{mid}/part/{part}/content", params={"download": "true"}).content == b"\x01\x02" * 4_000_000


@pytest.mark.covers("DOCKER.read_only_root", "DOCKER.fresh_install")
def test_a_read_only_volume_is_reported_and_mail_is_not_accepted(box):
    """Nowhere to store anything: the container has to end or to say so, never to accept mail that is lost."""
    b = box()
    docker("run", "-d", "--name", b.name, "-p", f"127.0.0.1:{b.http}:8080", "-p", f"127.0.0.1:{b.smtp}:2525", "--read-only", "--tmpfs", "/tmp",
           "-v", f"{b.volume}:/fakesmtp:ro", IMAGE)
    code, log = b.wait_exit()
    assert code != 0 and ("read-only" in log.lower() or "readonly" in log.lower() or "denied" in log.lower()), log[-1500:]


@pytest.mark.covers("DOCKER.session_keys")
def test_session_keys_are_encrypted_and_sessions_survive_a_new_container(box):
    b = box().run(); b.wait_healthy()
    a = b.api()
    data = "/fakesmtp/HuherkoFakeSMTP"
    key = docker("exec", b.name, "sh", "-c", f"cat {data}/session-keys/key-*.xml")
    assert "EncryptedData" in key and "masterKey" not in key
    assert docker("exec", b.name, "stat", "-c", "%a %U", "/fakesmtp-keys/session-keys.pfx") == "600 app"
    assert docker("exec", b.name, "find", data, "-name", "session-keys.pfx") == "", "the data volume must not contain the certificate"
    assert "No XML encryptor" not in b.logs() and "Session keys are encrypted" in b.logs()

    docker("rm", "-f", b.name); b.run(); b.wait_healthy()
    assert a.get("/api/Messages").status_code == 200, "both volumes: the session goes on"

    docker("rm", "-f", b.name); docker("volume", "rm", b.keys); b.run(); b.wait_healthy()
    assert a.get("/api/Messages").status_code == 401, "without the certificate the data volume does not keep a session valid"
    assert b.api().get("/api/Messages").status_code == 200


@pytest.mark.covers("DOCKER.session_keys")
@pytest.mark.parametrize("case", ["empty certificate file", "folder that is not writable"])
def test_without_a_usable_certificate_the_keys_stay_in_memory(box, case):
    """The container still works, and nothing readable is written to the data volume."""
    b = box(env={} if case.startswith("empty") else {"SESSIONKEYS__CERTIFICATEDIRECTORY": "/app/keys"})
    if case.startswith("empty"):
        docker("run", "--rm", "--entrypoint", "touch", "-v", f"{b.keys}:/fakesmtp-keys", IMAGE, "/fakesmtp-keys/session-keys.pfx")
    b.run(); b.wait_healthy()
    a = b.api()
    assert a.get("/api/Messages").status_code == 200
    assert "The session keys cannot be stored encrypted" in b.logs()
    assert docker("exec", b.name, "find", "/fakesmtp", "/fakesmtp-keys", "-name", "key-*.xml") == ""
    docker("restart", b.name); b.wait_healthy()
    assert a.get("/api/Messages").status_code == 401
