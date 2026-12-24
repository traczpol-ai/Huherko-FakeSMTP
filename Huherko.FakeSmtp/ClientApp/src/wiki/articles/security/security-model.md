---
title: Security model
summary: Roles, permissions and what is protected how. Read this first.
order: 10
keywords: security, roles, permissions, scope, bezpieczeństwo, role, uprawnienia, zakres
related: users, access-rules, panel-protection, security-checklist, api-authentication
features: ACL.user_scope, ACL.bcc_header, API.sweep.anonymous, API.sweep.user_role
---
## Two roles

| | User | Administrator |
| --- | --- | --- |
| Messages | only those that the [access rules](wiki:access-rules) allow | all |
| Folders, mail rules, API tokens | own | own |
| Sending out of the server | no | yes, through [relay rules](wiki:relay-rules) |
| Settings, accounts, logs | no | yes |

A new user sees nothing until an administrator creates a rule.

## Three questions for every request

1. **Who is it?** Password, [passkey](wiki:passkeys), [Microsoft Entra ID](wiki:entra-id) or [API token](wiki:api-tokens). Only the login page, the health check and the branding are open without a sign-in.
2. **Which messages?** The access rules of the user and of all active groups. The same filter works in the panel, search, counters, live updates, API, exports, IMAP and POP3.
3. **Which actions?** Permissions:

| Permission | Allows |
| --- | --- |
| Can mark messages as read | read and unread marks |
| Can delete messages | [deleting from the server](wiki:delete-messages) for everybody |
| Can see all recipients (incl. BCC) | hidden recipients |
| `EXPORT_...` | [export](wiki:export-permissions) in one format |

A message outside the scope answers "not found", exactly as if it did not exist.

## What is stored how

| Data | Protection |
| --- | --- |
| Passwords of accounts | hash only |
| API tokens | SHA-256 hash; the value is shown once |
| Passkeys | public key only |
| Relay passwords | readable in the database, never shown in the panel or the API |
| Entra client secrets | only in the configuration, never in the database |
| Keys of the session cookies | encrypted: on Windows by the system, elsewhere with a [certificate](wiki:other-settings#session-keys-on-linux) outside the data directory |
| Messages, TLS key | not encrypted; protected by the rights of the [data directory](wiki:data-directory) |

## Not covered

- SMTP accepts mail from everybody in the network by default. See [SMTP authentication](wiki:smtp-authentication).
- A person who can read the data directory can read all messages.
- One server cannot be divided into several independent areas; administrators see everything.
