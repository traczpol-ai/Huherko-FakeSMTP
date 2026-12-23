---
title: TLS for mail servers
summary: STARTTLS and implicit TLS for SMTP, IMAP and POP3.
order: 40
admin: true
keywords: tls, ssl, starttls, implicit, 465, 587, 993, 995, szyfrowanie, certyfikat
related: tls-certificate, listeners, imap-server, pop3-server, panel-https
features: SMTP.tls, IMAP.starttls, IMAP.secure_required_default, POP3.stls, POP3.secure_required_default, CONFIG.tls_starttls, CONFIG.tls_implicit, CONFIG.no_tls_by_default
where: Settings, SMTP Server, IMAP Server, POP3 Server
access: Administrator
requires: a certificate; without one the server creates its own
status: verified
---
TLS is **off** by default for all three mail servers. Switch it on before people send passwords over a network.

## Step by step

1. Install a certificate in Settings, [TLS certificate](wiki:tls-certificate). For a first test the self-signed certificate of the server is enough.
2. Open the tab of the server, choose the **TLS mode** and press **Save**.
3. Set the same mode in the mail program.
4. Check the result with the example below.

## Options and defaults

| Mode | Meaning | Usual ports |
| --- | --- | --- |
| None | no encryption | 25, 143, 110 |
| STARTTLS | the connection starts without encryption and changes to TLS when the client asks | 25, 587, 143, 110 |
| Implicit TLS | TLS from the first byte | 465, 993, 995 |

| Setting | Default |
| --- | --- |
| `ServerOptions:TlsMode` (SMTP), `ServerOptions:ImapTlsMode`, `ServerOptions:Pop3TlsMode` | `None` |
| `ServerOptions:SecureConnectionRequired` (SMTP) | off: a client may send without TLS |
| `ServerOptions:ImapSecureConnectionRequired`, `ServerOptions:Pop3SecureConnectionRequired` | on: no password without TLS on a listener that has a TLS mode |
| `ServerOptions:SslProtocols`, `ServerOptions:TlsCipherSuites` | choice of the operating system |

"Require Secure Connection" does nothing on a listener with the mode None, because the client could not encrypt at all.

## Example

```bash
openssl s_client -connect localhost:25 -starttls smtp   # STARTTLS
openssl s_client -connect localhost:993                 # implicit TLS
```

The expected output contains the certificate and "Verify return code".

## Problems and fixes

| Problem | Fix |
| --- | --- |
| The client hangs or reports a wrong version | the modes differ: "SSL/TLS" in the client means implicit TLS, "STARTTLS" is the other mode |
| Certificate warning | the certificate is self-signed or does not contain the name that the client uses |
| `451 Secure connection required` | switch on TLS in the application |
| `LOGIN` or `USER` is refused | the connection is not encrypted yet; use STARTTLS |

## Limitations

- All listeners use the same certificate.
- One listener has one mode. For two modes add a second [listener](wiki:listeners).
- Cipher suites cannot be chosen on Windows.

## Security

A change of the mode restarts SMTP and IMAP. [Diagnostics](wiki:diagnostics-screen) warns about every IMAP and POP3 listener that accepts passwords without TLS from the network.
