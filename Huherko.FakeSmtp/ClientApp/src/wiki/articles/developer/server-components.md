---
title: Server components
summary: Classes and folders behind each function, and the way of a message through them.
order: 20
admin: true
keywords: classes, services, controllers, taskqueue, komponenty serwera, klasy, usługi
related: project-structure, smtp-processing, extend
---
## Way of a message

1. `Rnwood.SmtpServer` reads the conversation and calls the events in `Server/FakeSmtpServer.cs`.
2. `ScriptingHost` runs the [expressions](wiki:smtp-expressions).
3. `MailboxRouter` chooses the [mailbox](wiki:mailbox-routing) for each recipient.
4. `MessageConverter` and `MimeMetadata` prepare the row of the database.
5. `TaskQueue` writes one message after another. `250` is sent after the writing.
6. `Server/MailRules` applies the rules of the users; `Server/Relay` sends in the background.
7. `Hubs/NotificationsSender` informs the open panels of the users who may see the message.

## Folders in `Server`

| Folder | Function |
| --- | --- |
| `Acl` | access rules, expressions, object groups; one filter for all channels |
| `Audit` | audit log and read log |
| `Auth` | check of OAuth2 tokens |
| `Branding` | name and logo |
| `Deployment` | `--deployment-info` |
| `Diagnostics` | diagnostics report |
| `Entra` | Microsoft sign-in |
| `Export`, `Transfer` | exports, import and sharing |
| `FileLog` | log files |
| `Html` | cleaning of HTML, response headers |
| `Http` | limits for requests |
| `Identity` | accounts, passwords, passkeys, tokens, policies, API gate |
| `Imap`, `Pop3`, `MailAccess` | IMAP and POP3 with the common view of a mailbox |
| `Listeners` | ports |
| `Mail`, `MailRules` | personal folders, marks and rules |
| `Relay`, `Sending` | relay rules, outgoing mail |
| `Retention` | deletion of old data |
| `Search` | list and filters |
| `Settings` | classes of the options |
| `SmtpAuth`, `Tls` | sign-in over SMTP, certificates, HTTPS redirect |

## Rules that must not be broken

- Every read of messages goes through `IMessageAccessService`. Never query the messages without its filter.
- The policy of a controller is on the server; the panel only hides buttons.
- Nothing leaves the server without the relay rules.
- Every change by an administrator writes an audit event without secrets.
