"""Modes without the web panel: messages on standard output (--delivertostdout, --exitafter) and the terminal interface (--tui)."""
import os
import re
import select
import struct
import subprocess
import sys
import tempfile
import time

import pytest

from harness import find_app, free_port, make_message, send

pytestmark = pytest.mark.layer("regression")
BEGIN, END = "--- BEGIN FAKESMTP MESSAGE ---", "--- END FAKESMTP MESSAGE ---"


class Target:
    """What harness.send needs to know about a server."""

    def __init__(self):
        self.smtp_port, self.http_port, self.dir = free_port(), free_port(), tempfile.mkdtemp(prefix="fakesmtp-cli-")

    def command(self, *extra):
        return find_app() + [f"--smtpport={self.smtp_port}", "--imapport=", "--pop3port=", "--disableipv6", f"--urls=http://127.0.0.1:{self.http_port}",
                             f"--baseappdatapath={self.dir}", *extra]

    def smtp(self, timeout=30):
        import smtplib
        return smtplib.SMTP("127.0.0.1", self.smtp_port, timeout=timeout)

    def send_when_ready(self, message, seconds=60):
        deadline = time.time() + seconds
        while True:
            try:
                return send(self, message)
            except OSError:
                if time.time() > deadline:
                    raise
                time.sleep(0.3)


def capture(mailboxes, exit_after, subjects):
    t = Target()
    with open(os.path.join(t.dir, "err.log"), "wb") as err:
        p = subprocess.Popen(t.command(f"--delivertostdout={mailboxes}", f"--exitafter={exit_after}"), stdout=subprocess.PIPE, stderr=err)
        try:
            for s in subjects:
                t.send_when_ready(make_message(subject=s))
            try:
                out, _ = p.communicate(timeout=20)
                return p.returncode, out.decode()
            except subprocess.TimeoutExpired:
                p.kill()
                return None, p.communicate()[0].decode()
        finally:
            if p.poll() is None:
                p.kill()


@pytest.mark.covers("CLI.capture_stdout")
def test_messages_on_stdout_and_exit_after_the_last_one():
    code, out = capture("*", 2, ["pipeline one", "pipeline two"])
    assert code == 0, (code, out[-500:])
    assert out.count(BEGIN) == 2 and out.count(END) == 2
    assert out.strip().startswith(BEGIN) and out.strip().endswith(END), "only messages on standard output"
    assert "Subject: pipeline one" in out and "Subject: pipeline two" in out


@pytest.mark.covers("CLI.capture_stdout")
def test_messages_of_other_mailboxes_are_not_printed():
    """Negative and boundary (empty output): the message goes to Default, so nothing is printed and the limit of 1 is not reached."""
    code, out = capture("no-such-mailbox", 1, ["not printed"])
    assert code is None and BEGIN not in out and "not printed" not in out


@pytest.mark.covers("CLI.capture_stdout", "CLI.terminal_ui", "CLI.options")
@pytest.mark.parametrize("mode", ["--delivertostdout=*", "--tui"])
@pytest.mark.parametrize("argument", ["--exitafter=many", "--SMTPPORT=2525", "--no-such-argument"])
def test_wrong_arguments_are_refused(mode, argument):
    """Negative: an invalid number, a name in the wrong case and an unknown name end the program with an error."""
    r = subprocess.run(Target().command(mode, argument), capture_output=True, text=True, timeout=50)
    assert r.returncode != 0, "an invalid argument is refused"
    assert argument.lstrip("-").split("=")[0].lower() in (r.stdout + r.stderr).lower() or "many" in r.stdout + r.stderr


@pytest.mark.covers("CLI.terminal_ui")
@pytest.mark.skipif(sys.platform == "win32", reason="needs a pseudo terminal")
def test_terminal_interface_shows_a_message_and_ends_with_f10():
    import fcntl
    import pty
    import termios
    master, slave = pty.openpty()
    fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack("HHHH", 40, 160, 0, 0))
    t = Target()
    p = subprocess.Popen(t.command("--tui"), stdin=slave, stdout=slave, stderr=slave, env=dict(os.environ, TERM="xterm-256color"), start_new_session=True)
    os.close(slave)
    screen = b""

    def wait_for(text, seconds=25):
        nonlocal screen
        deadline = time.time() + seconds
        while time.time() < deadline:
            if select.select([master], [], [], 0.2)[0]:
                try:
                    screen += os.read(master, 65536)
                except OSError:
                    return False
            # The program moves the cursor instead of printing spaces, so white space does not count.
            if re.sub(r"\s", "", text) in re.sub(r"\x1b\[[0-9;?]*[A-Za-z]|\s", "", screen.decode(errors="replace")):
                return True
        return False

    try:
        assert wait_for("F10 Quit"), screen[-1500:]
        assert wait_for("Raw Source") and wait_for("Sessions")
        t.send_when_ready(make_message(subject="TUI-1"))
        assert wait_for("TUI-1", 20), "the list refreshes by itself"
        os.write(master, b"\x1b[21~")  # F10
        deadline = time.time() + 30
        while p.poll() is None and time.time() < deadline:
            wait_for("\0", 0.3)
        assert p.poll() is not None, "F10 ends the program"
    finally:
        if p.poll() is None:
            p.kill()
        os.close(master)
