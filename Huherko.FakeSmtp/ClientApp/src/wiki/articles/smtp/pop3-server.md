---
title: POP3 server
summary: Download the messages of your Inbox with simple tools.
order: 100
keywords: pop3, 110, 995, stls, dele, retr, pobieranie poczty
related: imap-server, mail-clients, mail-tls
features: POP3.login_list_retr_dele, POP3.bad_credentials, POP3.secure_required_default, POP3.stls
where: Settings, POP3 Server
access: every account reads its own mail; only an administrator changes the server
requires: an account with a permanent password, or an API token
status: verified
---
POP3 is meant for scripts and old programs. For daily work use [IMAP](wiki:imap-server) or the panel.

## Step by step

1. An administrator opens Settings, **POP3 Server**, sets port and TLS mode and presses **Save**.
2. Connect with your login and password.
3. The client sees the messages that were in your Inbox at the moment of the sign-in.

## Options and defaults

| Option | Default | Setting |
| --- | --- | --- |
| Port, empty = off | 110; off in the Windows installer | `ServerOptions:Pop3Port` |
| TLS mode | STARTTLS | `ServerOptions:Pop3TlsMode` |
| Require Secure Connection | on; matters only with a TLS mode | `ServerOptions:Pop3SecureConnectionRequired` |
| Deleting with `DELE` | off | `ServerOptions:Pop3DeleteEnabled`, not in the panel |
| Anonymous access | off | `ServerOptions:Pop3AllowAnonymous`, not in the panel |

Commands: `USER`, `PASS`, `AUTH`, `STAT`, `LIST`, `UIDL`, `RETR`, `TOP`, `DELE`, `RSET`, `NOOP`, `STLS`, `CAPA`, `QUIT`. A connection without activity ends after 10 minutes.

## Example

```python
import poplib, ssl
p = poplib.POP3("mail-test.example", 110)
p.stls(ssl.create_default_context())   # checks the certificate
p.user("alice")
p.pass_("correct horse battery staple")
print(p.stat())
p.quit()
```

## Problems and fixes

| Answer | Fix |
| --- | --- |
| `-ERR [AUTH] Authentication failed` | wrong password, locked account, temporary password or a passkey is required |
| `-ERR [AUTH] A secure connection is required, use STLS first` | use STARTTLS |
| `-ERR Deleting messages over POP3 is disabled on this server` | the administrator sets `Pop3DeleteEnabled` |
| `-ERR Permission denied: deleting messages is not allowed for this account` | the permission "Can delete messages" is missing |
| `-ERR Too many connections, try again later` | wait or raise `MaxConnections` |

## Limitations

- Only the Inbox is available, no other folders.
- A changed port or TLS mode may need a restart of the program, because the POP3 server does not watch the settings.

## Security

The connection is encrypted by default. Only an administrator can turn that off and has to [accept the risk](wiki:mail-tls): without TLS the password travels in readable form. Reading is recorded in the [read log](wiki:read-log).
