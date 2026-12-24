"""Black-box QA harness for Huherko FakeSMTP (stage 7).

Starts the real application as a child process (isolated data directory, free ports), creates the first
administrator, and offers thin HTTP / SMTP helpers. Standard library plus `requests` only.
No test here talks to anything except the process it started itself (never production).
"""
from __future__ import annotations

import html
import json
import os
import re
import shutil
import signal
import smtplib
import socket
import subprocess
import tempfile
import time
from email.message import EmailMessage
from pathlib import Path

import requests

ADMIN_USER = "qaadmin"
ADMIN_PASSWORD = "QA-Admin-Pass-2026!"


def free_port() -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def find_app() -> list[str]:
    """Command that starts the application: FAKESMTP_APP (dll or executable) or the Release build output."""
    app = os.environ.get("FAKESMTP_APP")
    if not app:
        root = Path(__file__).resolve().parents[2]
        app = str(root / "Huherko.FakeSmtp" / "bin" / "Release" / "net11.0" / "Huherko.FakeSmtp.dll")
    if app.endswith(".dll"):
        return [os.environ.get("DOTNET", "dotnet"), app]
    return [app]


class Server:
    """One application process with its own data directory. restart() keeps the data (persistence tests)."""

    def __init__(self, extra_args: list[str] | None = None, env: dict[str, str] | None = None, workdir: str | None = None):
        self.dir = Path(tempfile.mkdtemp(prefix="fakesmtp-qa-"))
        self.http_port, self.smtp_port, self.imap_port, self.pop3_port = (free_port() for _ in range(4))
        self.extra_args = extra_args or []
        self.env = env or {}
        self.workdir = workdir
        self.proc: subprocess.Popen | None = None
        self.log_path = self.dir / "server.log"
        self.base = f"http://127.0.0.1:{self.http_port}"

    # ---- lifecycle -------------------------------------------------------------------------------------------
    def start(self, timeout: float = 90.0) -> "Server":
        """Starts the process. A free port found a moment earlier can be taken by another process before the application binds
        it (seen on busy CI runners); on a first start with harness-chosen ports that is retried with new ports. Any other
        exit is reported as it is."""
        for attempt in range(4):
            try:
                return self._start(timeout)
            except RuntimeError as ex:
                first = not getattr(self, "_started_once", False)
                chosen = not any(a.split("=")[0].lower() in ("--urls", "--smtpport", "--imapport", "--pop3port") for a in self.extra_args)
                if attempt == 3 or not (first and chosen and "address already in use" in str(ex).lower()):
                    raise
                self.http_port, self.smtp_port, self.imap_port, self.pop3_port = (free_port() for _ in range(4))
                self.base = f"http://127.0.0.1:{self.http_port}"
        raise AssertionError("unreachable")

    def _start(self, timeout: float) -> "Server":
        base = [
            f"--urls={self.base}", f"--smtpport={self.smtp_port}", f"--imapport={self.imap_port}",
            f"--pop3port={self.pop3_port}", "--disableipv6", f"--baseappdatapath={self.dir / 'data'}",
            "--db=qa.db",
        ]
        overridden = {a.split("=")[0].lower() for a in self.extra_args}      # an option given by the test replaces the default
        cmd = find_app() + [a for a in base if a.split("=")[0].lower() not in overridden] + self.extra_args
        env = dict(os.environ, **self.env)
        env.setdefault("DOTNET_CLI_TELEMETRY_OPTOUT", "1")
        cwd = self.workdir or str(Path(find_app()[-1]).parent)
        self.log = open(self.log_path, "ab")
        self.proc = subprocess.Popen(cmd, stdout=self.log, stderr=subprocess.STDOUT, env=env, cwd=cwd)
        deadline = time.time() + timeout
        while time.time() < deadline:
            if self.proc.poll() is not None:
                raise RuntimeError(f"application exited with {self.proc.returncode}:\n{self.tail()}")
            try:
                if requests.get(self.base + "/api/Version", timeout=2).status_code in (200, 401):
                    self._started_once = True
                    return self
            except requests.RequestException:
                pass
            time.sleep(0.3)
        raise RuntimeError("application did not start in time:\n" + self.tail())

    def stop(self, kill: bool = False) -> None:
        if self.proc and self.proc.poll() is None:
            self.proc.send_signal(signal.SIGKILL if kill else signal.SIGTERM)
            try:
                self.proc.wait(30)
            except subprocess.TimeoutExpired:
                self.proc.kill()
                self.proc.wait()
        self.proc = None

    def restart(self, kill: bool = False) -> "Server":
        self.stop(kill)
        return self.start()

    def cleanup(self) -> None:
        self.stop()
        shutil.rmtree(self.dir, ignore_errors=True)

    def tail(self, n: int = 4000) -> str:
        try:
            return self.log_path.read_text(errors="replace")[-n:]
        except OSError:
            return ""

    @property
    def pid(self) -> int:
        return self.proc.pid

    # ---- clients ---------------------------------------------------------------------------------------------
    def admin(self) -> "Api":
        return Api.login(self, ADMIN_USER, ADMIN_PASSWORD, create_admin=True)

    def smtp(self, timeout: float = 30) -> smtplib.SMTP:
        return smtplib.SMTP("127.0.0.1", self.smtp_port, timeout=timeout)


class Api:
    """Requests session. Panel session (cookie + XSRF + Sec-Fetch-Site) or bearer token."""

    def __init__(self, server: Server, session: requests.Session):
        self.server, self.s, self.base = server, session, server.base

    @staticmethod
    def login(server: Server, user: str, password: str, create_admin: bool = False) -> "Api":
        s = requests.Session()
        s.headers["Sec-Fetch-Site"] = "same-origin"  # as a browser does for the panel
        if create_admin:
            r = s.get(server.base + "/setup")
            m = re.search(r'name="__RequestVerificationToken" value="([^"]+)"', r.text)
            if m:  # setup page is open only until the first administrator exists
                r = s.post(server.base + "/setup", data={
                    "__RequestVerificationToken": html.unescape(m.group(1)), "login": user, "password": password,
                    "confirmPassword": password})
                assert r.status_code == 200, f"setup: {r.status_code} {r.text[:200]}"
        s.get(server.base + "/api/account/me")
        r = s.post(server.base + "/api/account/login", json={"userName": user, "password": password},
                   headers={"X-XSRF-TOKEN": s.cookies.get("XSRF-TOKEN", "")})
        assert r.status_code == 200, f"login {user}: {r.status_code} {r.text[:300]}"
        s.headers["X-XSRF-TOKEN"] = s.cookies.get("XSRF-TOKEN", "")
        return Api(server, s)

    @staticmethod
    def bearer(server: Server, token: str) -> "Api":
        s = requests.Session()
        s.headers["Authorization"] = f"Bearer {token}"
        return Api(server, s)

    def request(self, method: str, path: str, **kw) -> requests.Response:
        kw.setdefault("timeout", 60)
        return self.s.request(method, self.base + path, **kw)

    def get(self, path, **kw): return self.request("GET", path, **kw)
    def post(self, path, **kw): return self.request("POST", path, **kw)
    def put(self, path, **kw): return self.request("PUT", path, **kw)
    def delete(self, path, **kw): return self.request("DELETE", path, **kw)

    def create_token(self, name="qa", days=1) -> str:
        r = self.post("/api/account/tokens", json={"name": name, "expiresInDays": days})
        assert r.status_code == 200, r.text
        return r.json()["value"]

    def token_client(self) -> "Api":
        return Api.bearer(self.server, self.create_token())

    def create_user(self, name: str, password: str | None = None, role="User", **flags) -> dict:
        password = password or "Tymczasowe-Haslo-Zielone-2026"
        body = {"userName": name, "role": role, "password": password, "confirmPassword": password, **flags}
        r = self.post("/api/admin/users", json=body)
        assert r.status_code == 201, f"{r.status_code} {r.text}"
        return r.json()

    # ---- messages --------------------------------------------------------------------------------------------
    def messages(self, **params) -> dict:
        r = self.get("/api/Messages", params=params)
        assert r.status_code == 200, r.text
        return r.json()

    def wait_messages(self, count: int, timeout: float = 30, **params) -> dict:
        deadline = time.time() + timeout
        last = None
        params.setdefault("pageSize", 100)
        while time.time() < deadline:
            last = self.messages(**params)
            if last["rowCount"] >= count:
                return last
            time.sleep(0.2)
        raise AssertionError(f"expected {count} messages, have {last and last['rowCount']}")

    def delete_all_messages(self) -> None:
        self.delete("/api/Messages/*")


def make_message(sender="qa@sender.test", to=("rcpt@host.test",), subject="QA", text="body", html_body=None,
                 attachments=(), cc=(), extra_headers=None, message_id=None) -> EmailMessage:
    m = EmailMessage()
    m["From"], m["To"] = sender, ", ".join(to)
    if cc:
        m["Cc"] = ", ".join(cc)
    m["Subject"] = subject
    if message_id:
        m["Message-ID"] = message_id
    for k, v in (extra_headers or {}).items():
        m[k] = v
    m.set_content(text)
    if html_body:
        m.add_alternative(html_body, subtype="html")
    for name, data, mt, st in attachments:
        m.add_attachment(data, maintype=mt, subtype=st, filename=name)
    return m


def send(server: Server, msg: EmailMessage, to_addrs=None, from_addr=None) -> dict:
    with server.smtp() as c:
        return c.send_message(msg, from_addr=from_addr, to_addrs=to_addrs)


class SmtpSink:
    """Minimal SMTP server standing in for an upstream relay: records envelopes and message data."""

    def __init__(self):
        import threading
        self.messages: list[dict] = []
        self.connections = 0
        self._srv = socket.socket()
        self._srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        self._srv.bind(("127.0.0.1", 0))
        self._srv.listen(64)
        self.port = self._srv.getsockname()[1]
        self._stop = False
        self._t = threading.Thread(target=self._run, daemon=True)
        self._t.start()

    def _run(self):
        import threading
        while not self._stop:
            try:
                c, _ = self._srv.accept()
            except OSError:
                return
            self.connections += 1
            threading.Thread(target=self._serve, args=(c,), daemon=True).start()

    def _serve(self, c):
        f = c.makefile("rwb")
        w = lambda t: (f.write(t.encode() + b"\r\n"), f.flush())
        env = {"from": None, "to": []}
        try:
            w("220 sink")
            while True:
                line = f.readline()
                if not line:
                    return
                u = line.decode(errors="replace").strip()
                up = u.upper()
                if up.startswith("EHLO"):
                    w("250-sink"); w("250 8BITMIME")
                elif up.startswith("HELO"):
                    w("250 sink")
                elif up.startswith("MAIL FROM"):
                    env = {"from": u[10:].strip("<> ").split(">")[0].strip("<"), "to": []}; w("250 ok")
                elif up.startswith("RCPT TO"):
                    env["to"].append(u[8:].split(">")[0].strip("<> ")); w("250 ok")
                elif up == "DATA":
                    w("354 go")
                    data = b""
                    while True:
                        l = f.readline()
                        if l in (b".\r\n", b""):
                            break
                        data += l[1:] if l.startswith(b"..") else l
                    self.messages.append({**env, "data": data}); w("250 queued")
                elif up == "RSET":
                    w("250 ok")
                elif up == "QUIT":
                    w("221 bye"); return
                else:
                    w("250 ok")
        except OSError:
            pass
        finally:
            c.close()

    def close(self):
        self._stop = True
        try:
            self._srv.shutdown(socket.SHUT_RDWR)     # wakes accept(); after close() alone Linux still serves one more connection
        except OSError:
            pass
        self._srv.close()
