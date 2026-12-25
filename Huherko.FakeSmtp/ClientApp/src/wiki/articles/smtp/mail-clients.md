---
title: Set up a mail program
summary: Values for Outlook, Thunderbird and other programs, also with a passkey.
order: 110
keywords: outlook, thunderbird, mail client, imap settings, smtp settings, konfiguracja programu pocztowego, klient poczty
related: imap-server, pop3-server, smtp-server, passkeys, api-tokens
features: IMAP.login_list_fetch, POP3.login_list_retr_dele, SMTP.auth
where: your mail program
access: every account
requires: the IMAP or POP3 server is switched on
status: partly-verified
statusNote: The protocols are tested automatically with standard libraries. Outlook and Thunderbird were not tested by the project.
---
Ask your administrator for the name of the server, the ports and the encryption.

## Step by step

### Thunderbird

1. Open Account Settings, Account Actions, **Add Mail Account**.
2. Type a name, any e-mail address and your password and choose **Configure manually**.
3. Incoming: IMAP, server, port 143 or 993, the encryption from your administrator, authentication **Normal password**, user name = your login.
4. Outgoing: the same server, port 25, without authentication.
5. Press **Done**.

### Outlook

1. Choose **Add Account**, type any address and then the manual set-up with **IMAP**.
2. Incoming: server, port, encryption, your login and password.
3. Outgoing: the same server and port 25.

## Options and defaults

IMAP and POP3 use **STARTTLS** unless your administrator changed it.

| Protocol | Port without TLS | STARTTLS | Implicit TLS |
| --- | --- | --- | --- |
| IMAP | 143 | 143 | 993 |
| POP3 | 110 | 110 | 995 |
| SMTP | 25 | 25 or 587 | 465 |

Which of them exist is decided by the administrator. The user name is your **login**, not an e-mail address (unless your login is one).

## Example

An account that needs a [passkey](wiki:passkeys) signs in with OAuth2: method **XOAUTH2**, user name `alice`, access token = an [API token](wiki:api-tokens) `fakesmtp_...`. A mail program that offers only the OAuth2 page of a provider cannot do this; use a program or script that accepts a ready token.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| Connection refused | the protocol is off, the port is wrong, or the firewall blocks it |
| Login fails | change a temporary password in the panel first; wait 5 minutes after five failures |
| "A secure connection is required, use STARTTLS first" (POP3: `STLS`) | the program does not encrypt: choose STARTTLS |
| Certificate warning | the server uses a self-signed certificate; the administrator can [install a real one](wiki:tls-certificate) |
| Sent mail does not arrive outside | this server captures mail; it does not deliver it |

## Limitations

Mail that you send with the program becomes a captured message. It is visible to you only if an access rule matches it.

## Security

Do not accept a certificate warning on a network that you do not trust.
