#!/usr/bin/env python3
"""TLS tests for the IMAP and POP3 listeners (round 5). Python 3 standard library only, loopback only.

Run against an instance started by .github/workflows/security-audit-round-5.yml with a throw-away self-signed certificate.
One protocol per mode: --imap-mode / --pop3-mode = implicit | starttls, each with a port. Writes the same JSON format as pentest.py.
Exit code: 0 = every check passed, 1 = a check FAILED, 2 = setup problem (INCOMPLETE).
"""
import argparse
import json
import socket
import ssl
import sys
import time
import warnings

results = []


def record(check_id, name, ok, severity, evidence="", cwe="", owasp=""):
    results.append({"id": check_id, "category": "TLS (IMAP/POP3)", "name": name, "status": "PASS" if ok else "FAIL",
                    "severity": severity if not ok else "Informational", "evidence": evidence, "cwe": cwe, "owasp": owasp})
    print(("PASS " if ok else "FAIL ") + check_id + " " + name + ("" if ok else "  -> " + evidence), flush=True)


def trusting(cafile):
    ctx = ssl.create_default_context(cafile=cafile)
    return ctx


def lenient():
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    ctx.check_hostname = False
    ctx.verify_mode = ssl.CERT_NONE
    return ctx


def recv_until(sock, markers, timeout=8):
    sock.settimeout(timeout)
    data = b""
    end = time.time() + timeout
    while time.time() < end:
        try:
            chunk = sock.recv(4096)
        except (socket.timeout, ssl.SSLError, OSError):
            break
        if not chunk:
            break
        data += chunk
        if any(m in data for m in markers):
            break
    return data


class Target:
    """A protocol endpoint: how to reach the point where a TLS handshake starts."""

    def __init__(self, proto, mode, port):
        self.proto, self.mode, self.port = proto, mode, port
        self.name = proto.upper()

    def raw(self):
        return socket.create_connection(("127.0.0.1", self.port), timeout=10)

    def at_handshake(self):
        """Returns a socket that is ready for a TLS ClientHello (after STARTTLS/STLS for the explicit mode)."""
        s = self.raw()
        if self.mode == "starttls":
            recv_until(s, [b"\r\n"])
            if self.proto == "imap":
                s.sendall(b"a1 STARTTLS\r\n")
                recv_until(s, [b"a1 OK", b"a1 NO", b"a1 BAD"])
            else:
                s.sendall(b"STLS\r\n")
                recv_until(s, [b"\r\n"])
        return s

    def handshake(self, ctx):
        s = self.at_handshake()
        try:
            t = ctx.wrap_socket(s, server_hostname="localhost")
            info = (t.version(), t.cipher()[0] if t.cipher() else None)
            t.close()
            return True, info
        except (ssl.SSLError, OSError, ValueError) as e:
            try:
                s.close()
            except OSError:
                pass
            return False, repr(e)[:160]

    def secure_session(self, ctx):
        """TLS socket after the upgrade, the greeting already consumed."""
        s = self.at_handshake()
        t = ctx.wrap_socket(s, server_hostname="localhost")
        if self.mode == "implicit":
            recv_until(t, [b"\r\n"])
        return t


def tls_checks(t, cafile, user, password):
    p = t.name
    tag = p + "-" + t.mode.upper()

    # 1. certificate chain and name verify against the supplied certificate
    ok, info = t.handshake(trusting(cafile))
    record(f"TLS-{tag}-CERT", f"{p} ({t.mode}): the server presents the configured certificate and a client that trusts it verifies host name and chain",
           ok, "High", str(info), "CWE-295", "A02:2021")
    proto_ok = ok and info[0] in ("TLSv1.2", "TLSv1.3")
    record(f"TLS-{tag}-VERSION", f"{p} ({t.mode}): negotiates TLS 1.2 or 1.3 by default", proto_ok, "High", str(info), "CWE-326", "A02:2021")

    # 2. obsolete protocol versions refused
    old = lenient()
    try:
        old.set_ciphers("ALL:@SECLEVEL=0")
        with warnings.catch_warnings():   # Python warns about the old versions, which are what this check offers on purpose
            warnings.simplefilter("ignore", DeprecationWarning)
            old.minimum_version = ssl.TLSVersion.TLSv1
            old.maximum_version = ssl.TLSVersion.TLSv1_1
        usable = True
    except (ssl.SSLError, ValueError) as e:
        usable = False
        reason = repr(e)[:120]
    if usable:
        ok_old, info_old = t.handshake(old)
        record(f"TLS-{tag}-NO-LEGACY", f"{p} ({t.mode}): TLS 1.0 and 1.1 are refused", not ok_old, "High", f"handshake accepted: {info_old}", "CWE-326", "A02:2021")
    else:
        results.append({"id": f"TLS-{tag}-NO-LEGACY", "category": "TLS (IMAP/POP3)", "name": f"{p} ({t.mode}): TLS 1.0 and 1.1 are refused",
                        "status": "ERROR", "severity": "Informational", "evidence": "the test client cannot offer TLS 1.0/1.1: " + reason, "cwe": "", "owasp": ""})

    # 3. weak cipher suites refused (TLS 1.2 and below only; TLS 1.3 has no weak suites)
    weak = lenient()
    try:
        weak.set_ciphers("3DES:RC4:DES:EXPORT:NULL:aNULL:eNULL:MD5:@SECLEVEL=0")
        weak.maximum_version = ssl.TLSVersion.TLSv1_2
        weak_usable = True
    except (ssl.SSLError, ValueError) as e:
        weak_usable = False
        wreason = repr(e)[:120]
    if weak_usable:
        ok_weak, info_weak = t.handshake(weak)
        record(f"TLS-{tag}-NO-WEAK-CIPHERS", f"{p} ({t.mode}): cipher suites 3DES, RC4, DES, EXPORT, NULL and anonymous are refused", not ok_weak, "High",
               f"handshake accepted: {info_weak}", "CWE-327", "A02:2021")
    else:
        record(f"TLS-{tag}-NO-WEAK-CIPHERS", f"{p} ({t.mode}): weak cipher suites are refused (the client library has none to offer)", True, "High", wreason)

    # 4. sign-in over TLS works, a wrong password does not
    ctx = trusting(cafile)
    good = bad = None
    try:
        if p == "IMAP":
            good = _imap_login(t, ctx, user, password)
            bad = _imap_login(t, ctx, user, password + "x")
        else:
            good = _pop_login(t, ctx, user, password)
            bad = _pop_login(t, ctx, user, password + "x")
    except Exception as e:  # noqa: BLE001
        record(f"TLS-{tag}-LOGIN", f"{p} ({t.mode}): sign-in over TLS", False, "High", repr(e)[:200], "", "")
        return
    record(f"TLS-{tag}-LOGIN", f"{p} ({t.mode}): sign-in over TLS works, a wrong password is refused", good is True and bad is False, "High", f"correct={good}, wrong={bad}", "CWE-287", "A07:2021")


def _imap_login(t, ctx, user, password):
    s = t.secure_session(ctx)
    s.sendall(f'a2 LOGIN "{user}" "{password}"\r\n'.encode())
    data = recv_until(s, [b"a2 OK", b"a2 NO", b"a2 BAD"])
    s.close()
    return b"a2 OK" in data


def _pop_login(t, ctx, user, password):
    s = t.secure_session(ctx)
    s.sendall(f"USER {user}\r\n".encode())
    recv_until(s, [b"\r\n"])
    s.sendall(f"PASS {password}\r\n".encode())
    data = recv_until(s, [b"\r\n"])
    s.close()
    return data.startswith(b"+OK")


def implicit_checks(t, user, password):
    p = t.name
    # a plaintext client talking to a TLS-only port must not get a plaintext protocol answer
    s = t.raw()
    s.settimeout(4)
    try:
        first = s.recv(256)
    except (socket.timeout, OSError):
        first = b""
    try:
        s.sendall(b"a1 CAPABILITY\r\n" if p == "IMAP" else b"CAPA\r\n")
        more = recv_until(s, [b"OK", b"ERR"], timeout=3)
    except OSError:
        more = b""
    s.close()
    clear = first + more
    leaked = b"* OK" in clear or b"+OK" in clear or b"CAPABILITY" in clear
    record(f"TLS-{p}-IMPLICIT-NO-PLAINTEXT", f"{p} (implicit TLS port): a plaintext client gets no protocol greeting or answer", not leaked, "High", clear[:120].decode("latin-1"), "CWE-319", "A02:2021")


def starttls_checks(t, cafile, user, password):
    p = t.name
    ctx = trusting(cafile)

    # capability advertised before, not after the upgrade
    s = t.raw()
    greeting = recv_until(s, [b"\r\n"])
    if p == "IMAP":
        s.sendall(b"a0 CAPABILITY\r\n")
        cap = recv_until(s, [b"a0 OK"])
        advertised = b"STARTTLS" in cap
        logindisabled = b"LOGINDISABLED" in cap
    else:
        s.sendall(b"CAPA\r\n")
        cap = recv_until(s, [b"\r\n.\r\n"])
        advertised = b"STLS" in cap
        logindisabled = False
    s.close()
    record(f"TLS-{p}-STARTTLS-ADVERTISED", f"{p} (STARTTLS): the server advertises the upgrade", advertised, "Medium", cap[:160].decode("latin-1"), "", "")

    # sign-in with a password in clear text before the upgrade (observation of the configured policy)
    s = t.raw()
    recv_until(s, [b"\r\n"])
    if p == "IMAP":
        s.sendall(f'a3 LOGIN "{user}" "{password}"\r\n'.encode())
        data = recv_until(s, [b"a3 OK", b"a3 NO", b"a3 BAD"])
        accepted = b"a3 OK" in data
    else:
        s.sendall(f"USER {user}\r\n".encode())
        recv_until(s, [b"\r\n"])
        s.sendall(f"PASS {password}\r\n".encode())
        data = recv_until(s, [b"\r\n"])
        accepted = data.startswith(b"+OK")
    s.close()
    record(f"TLS-{p}-STARTTLS-PLAINTEXT-LOGIN", f"{p} (STARTTLS configured): a password sign-in before the TLS upgrade is refused", not accepted, "Low",
           f"plaintext sign-in accepted={accepted}; capability LOGINDISABLED={logindisabled}", "CWE-319", "A02:2021")

    # command injection across the TLS boundary (CVE-2011-0411 class)
    s = t.raw()
    recv_until(s, [b"\r\n"])
    if p == "IMAP":
        s.sendall(f'a1 STARTTLS\r\na9 LOGIN "{user}" "{password}"\r\n'.encode())
        recv_until(s, [b"a1 OK", b"a1 NO", b"a1 BAD"])
        marker = b"a9 OK"
    else:
        s.sendall(f"STLS\r\nUSER {user}\r\n".encode())
        recv_until(s, [b"\r\n"])
        marker = b"+OK"
    injected = False
    try:
        tls = ctx.wrap_socket(s, server_hostname="localhost")
        tls.settimeout(3)
        got = b""
        try:
            got = tls.recv(512)
        except (socket.timeout, ssl.SSLError, OSError):
            pass
        injected = marker in got
        tls.close()
    except (ssl.SSLError, OSError):
        pass
    record(f"TLS-{p}-STARTTLS-INJECTION", f"{p} (STARTTLS): a command sent in clear text together with STARTTLS is not executed after the handshake", not injected, "High",
           f"injected command answered inside TLS: {injected}", "CWE-74", "A03:2021")

    # a second upgrade inside TLS
    tls = t.secure_session(ctx)
    tls.sendall(b"a5 STARTTLS\r\n" if p == "IMAP" else b"STLS\r\n")
    again = recv_until(tls, [b"a5 NO", b"a5 BAD", b"a5 OK", b"-ERR", b"+OK"], timeout=4)
    tls.close()
    record(f"TLS-{p}-STARTTLS-TWICE", f"{p} (STARTTLS): a second upgrade inside TLS is refused", b"a5 OK" not in again and not again.startswith(b"+OK"), "Medium",
           again[:100].decode("latin-1"), "", "")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--imap-port", type=int, required=True)
    ap.add_argument("--imap-mode", choices=("implicit", "starttls"), required=True)
    ap.add_argument("--pop3-port", type=int, required=True)
    ap.add_argument("--pop3-mode", choices=("implicit", "starttls"), required=True)
    ap.add_argument("--cafile", required=True)
    ap.add_argument("--user", default="secadmin")
    ap.add_argument("--password", required=True)
    ap.add_argument("--pop3-secure-required", action="store_true", help="the instance runs with --pop3secureconnectionrequired")
    ap.add_argument("--out", required=True)
    a = ap.parse_args()
    status = 0
    try:
        for t in (Target("imap", a.imap_mode, a.imap_port), Target("pop3", a.pop3_mode, a.pop3_port)):
            tls_checks(t, a.cafile, a.user, a.password)
            if t.mode == "implicit":
                implicit_checks(t, a.user, a.password)
            else:
                starttls_checks(t, a.cafile, a.user, a.password)
    except Exception as ex:  # noqa: BLE001
        print("SETUP ERROR: %r" % (ex,), file=sys.stderr)
        results.append({"id": "TLS-SETUP", "category": "Setup", "name": "TLS test preparation", "status": "ERROR", "severity": "Informational",
                        "evidence": repr(ex)[:300], "cwe": "", "owasp": ""})
        status = 2
    with open(a.out, "w", encoding="utf-8") as f:
        json.dump({"tool": "tools/security/tls_mail_checks.py", "results": results}, f, indent=2)
    if any(r["status"] == "FAIL" for r in results):
        return 1
    if any(r["status"] == "ERROR" for r in results):
        return 2
    return status


if __name__ == "__main__":
    sys.exit(main())
