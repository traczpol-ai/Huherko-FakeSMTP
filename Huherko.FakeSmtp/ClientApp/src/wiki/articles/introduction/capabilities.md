---
title: What it can do
summary: All functions on one page, with links to their articles.
order: 20
keywords: features, functions, list, możliwości, funkcje
related: what-is, how-it-works
---
## Receiving mail

| Function | Article |
| --- | --- |
| SMTP server with STARTTLS or implicit TLS and optional sign-in | [SMTP server](wiki:smtp-server), [SMTP authentication](wiki:smtp-authentication), [TLS for mail servers](wiki:mail-tls) |
| Several listeners on different ports and addresses | [Listeners](wiki:listeners) |
| Mailboxes with routing by recipient, header, source or account | [Mailbox routing](wiki:mailbox-routing) |
| JavaScript expressions that accept, refuse, delay or slow down mail | [Validation expressions](wiki:smtp-expressions) |
| Record of every SMTP conversation | [SMTP sessions](wiki:sessions) |

## Working with mail

| Function | Article |
| --- | --- |
| Message list with sorting, paging and live updates | [Message list](wiki:message-list) |
| Message view with HTML, text, source, headers and parts | [Read a message](wiki:read-messages) |
| Preview on phone and tablet sizes, dark and light colours, zoom | [Read a message](wiki:read-messages#preview-toolbar) |
| HTML compatibility and validation checks | [Analyse the HTML](wiki:analyse-html) |
| Search and field filters | [Search messages](wiki:search-messages) |
| Personal folders, read state and mail rules | [Folders](wiki:folders), [Mail rules](wiki:mail-rules) |
| Import, sharing and export (EML, MSG, CSV, XLSX, PDF, PST) | [Import](wiki:import-messages), [Share](wiki:share-messages), [Export](wiki:export-messages) |
| Reading over IMAP and POP3 | [IMAP server](wiki:imap-server), [POP3 server](wiki:pop3-server) |
| Sending, replying and relaying under rules | [Compose and reply](wiki:compose-and-reply), [Relay rules](wiki:relay-rules) |

## Administration

| Function | Article |
| --- | --- |
| Accounts, groups and permissions | [Users](wiki:users), [User groups](wiki:user-groups) |
| Access rules that decide who sees which mail | [Access rules](wiki:access-rules) |
| Passkeys and Microsoft Entra ID sign-in | [Require passkeys](wiki:passkey-policy), [Microsoft Entra ID](wiki:entra-id) |
| TLS certificate and HTTPS | [TLS certificate](wiki:tls-certificate), [HTTPS for the panel](wiki:panel-https) |
| Audit log, read log, server log and log files for a SIEM | [Audit log](wiki:audit-log), [Read log](wiki:read-log), [Log files](wiki:log-files) |
| Diagnostics and retention | [Diagnostics](wiki:diagnostics-screen), [Retention](wiki:retention) |
| Own name and logo | [Branding](wiki:branding) |

## Integration

REST API with tokens, built-in [API browser](wiki:api-browser), [health check](wiki:health-check) for Docker and monitoring, and [output of messages to standard output](wiki:capture-to-stdout) for build pipelines.

## What is not included

- No password sign-in without an account, no self-registration and no password reset by e-mail.
- No scripts or plug-ins except the JavaScript expressions of the SMTP server.
- No webhooks: other systems read new mail by polling the API.
- One TLS certificate for all listeners.
