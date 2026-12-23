---
title: SMTP server
summary: Ports, limits, start and stop, and how to send a test message.
order: 10
keywords: smtp, port, 25, 2525, limits, start, stop, serwer smtp, wysyłanie, konfiguracja
related: smtp-processing, smtp-authentication, mail-tls, listeners, sessions, smtp-expressions
features: SMTP.receive, SMTP.recipient_limit, SMTP.message_size_limit, SMTP.concurrent, SMTP.connection_limit_per_client, SMTP.reconnect, RESILIENCE.accept_loop, RESILIENCE.tls_handshake, TEST.compat, TEST.resource_exhaustion, CONFIG.max_message_size, CONFIG.recipient_limit, RFC5321.greeting, RFC5321.ehlo, RFC5321.helo, RFC1870.size, RFC6152.8bitmime
where: Settings, SMTP Server and General; status button in the header
access: everybody can send mail to it; only an administrator changes it
requires: nothing
status: verified
---
The SMTP server receives the mail of your applications. By default it listens on port 25 on all network addresses, needs no sign-in and accepts every sender and recipient.

## Step by step

### Connect an application

| Setting in the application | Value |
| --- | --- |
| Server | `localhost`, or the name or address of the computer |
| Port | 25, or the port that the administrator chose |
| Encryption | none, unless [TLS](wiki:mail-tls) is switched on |
| User name and password | empty, unless [sign-in](wiki:smtp-authentication) is required |

### Change the port

1. Open Settings, **SMTP Server**.
2. Change **Port Number** and press **Save**. The server restarts and the header shows the new port.
3. On Windows run `update-firewall-rules.ps1`, see [Install from the zip package](wiki:install-windows-zip#maintenance-scripts).

### Stop and start the server

An administrator clicks "SMTP server listening on port ..." in the header to stop the server and clicks again to start it. The panel stays available.

## Options and defaults

| Option | Default | Setting |
| --- | --- | --- |
| Port (0 = chosen automatically) | 25 | `ServerOptions:Port` |
| Allow remote connections | on | `ServerOptions:AllowRemoteConnections` |
| Bind address | all | `ServerOptions:BindAddress` |
| Host name in the greeting | name of the computer | `ServerOptions:HostName` |
| Largest message | 50 MB | `ServerOptions:MaxMessageSize` |
| Connections at the same time, for each listener | 100 | `ServerOptions:MaxConnections` |
| Connections from one address | 25 | `ServerOptions:MaxConnectionsPerClient` |
| Recipients of one message | 100 | `ServerOptions:MaxRecipientsPerMessage` |

Fixed limits: 30 seconds without data, 30 seconds for the TLS handshake, 15 minutes for one connection. All settings are in [Server settings](wiki:server-settings).

The server announces `SIZE`, `8BITMIME` and `SMTPUTF8`, and `STARTTLS` and `AUTH` when they are switched on.

## Example

With PowerShell:

```powershell
Send-MailMessage -SmtpServer localhost -Port 25 -From test@example.com -To user@example.com -Subject "Test" -Body "Hello"
```

With Python:

```python
import smtplib
from email.message import EmailMessage

m = EmailMessage()
m["From"], m["To"], m["Subject"] = "test@example.com", "user@example.com", "Test"
m.set_content("Hello")
with smtplib.SMTP("localhost", 25) as s:
    s.send_message(m)
```

The message appears in the list of everybody whose [access rules](wiki:access-rules) match it. An administrator always sees it.

## Problems and fixes

| Answer or problem | Fix |
| --- | --- |
| Connection refused | wrong port, server stopped, or bound to another address; look at [Diagnostics](wiki:diagnostics-screen) |
| Connection times out from another computer | firewall, or remote connections are off |
| `421 Too many connections` | raise `MaxConnections` or `MaxConnectionsPerClient`, or close connections in the application |
| `452 Too many recipients` | send in smaller parts or raise `MaxRecipientsPerMessage` |
| `452 Insufficient system storage` | too many large messages at the same time; try again |
| `552` | the message is larger than `MaxMessageSize` |
| `503 Send EHLO or HELO first` | the script has to greet before `MAIL` |
| `501` | an address is written without angle brackets or without a domain |

More answers are in [Error messages](wiki:error-messages#smtp-answers).

## Limitations

- The default SMTP listener cannot be switched off in the settings; bind it to `127.0.0.1` instead.
- `VRFY` and `EXPN` do not reveal whether an address exists.

## Security

The server accepts mail from anybody who can reach the port. Limit the network with the firewall or require [sign-in](wiki:smtp-authentication). Nothing is forwarded without [relay rules](wiki:relay-rules).
