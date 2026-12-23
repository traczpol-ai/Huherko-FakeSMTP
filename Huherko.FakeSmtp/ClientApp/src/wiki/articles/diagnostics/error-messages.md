---
title: Error messages
summary: SMTP answers, messages of the panel and exit codes with their meaning.
order: 70
keywords: error, message, code, 421, 450, 451, 452, 500, 501, 503, 530, 535, 550, 552, 554, 400, 401, 403, 404, 409, 429, błędy, komunikaty, kody błędów
related: troubleshooting, server-log, sessions, api-overview
---
Search for a part of your message with the search box of the Wiki, or find it below.

## SMTP answers

| Answer | Meaning | What to do |
| --- | --- | --- |
| `421 Too many connections, try again later` | limit of the listener or of this address | close connections; `MaxConnections`, `MaxConnectionsPerClient` |
| `421 Too many bad commands. Bye!` | the client does not speak SMTP | check the program; perhaps it expects TLS |
| `451 Secure connection required` | TLS is demanded | switch on STARTTLS in the client |
| `451 The message could not be stored, try again later` | database or disk problem | free disk space, [server log](wiki:server-log) |
| `452 Too many recipients` | more than `MaxRecipientsPerMessage` | send in parts |
| `452 Insufficient system storage, try again later` | too many large messages at once | try again later |
| `501 Must specify from address as MAIL FROM:<address> or MAIL FROM:<>` | wrong command | write the address in angle brackets |
| `501 The from address must have the form user@domain` | address without domain | use a complete address |
| `501 Must specify to address as RCPT TO:<user@domain>` | as above, for the recipient | |
| `Parameter ... is not recognised` | unknown option of a command | remove it |
| `503 Send EHLO or HELO first` | wrong order | greet first, also after STARTTLS |
| `503 Bad sequence of commands (no valid recipients)` | `DATA` without an accepted recipient | check the recipients |
| `530 Authentication is required` | sign-in is demanded | [configure a login](wiki:smtp-authentication) |
| `535` | wrong login or password | see [SMTP authentication](wiki:smtp-authentication#problems-and-fixes) |
| `550 Recipient rejected` | the recipient expression refused it | [expressions](wiki:smtp-expressions) |
| `552` | larger than `MaxMessageSize` | smaller message or higher limit |
| `554 Message rejected by MessageValidationExpression` | the message expression refused it | expressions |

Answers of [POP3](wiki:pop3-server#problems-and-fixes) and [IMAP](wiki:imap-server#problems-and-fixes) are in their articles.

## Sign-in

| Message | Meaning |
| --- | --- |
| Invalid login or password, or the account is temporarily locked. | wrong data, disabled account, or five failures: wait 5 minutes |
| Password sign-in is disabled. Use Microsoft sign-in. | an administrator switched passwords off for users |
| Passkey sign-in expired. Sign in again. | the confirmation took too long |
| Passkey verification failed. | another passkey or another address of the panel |
| Invalid, expired or revoked API token. | create a new [token](wiki:api-tokens) |
| Administrator bootstrap is closed: an administrator already exists. | use `--reset-admin-password` if nobody can sign in |
| Missing or invalid antiforgery token. Refresh the page and try again. | reload the page |

## Settings and administration

| Message | Meaning |
| --- | --- |
| Settings are locked or not stored in the data directory. | see [Lock the settings](wiki:configuration-sources#lock-the-settings) |
| Operation not allowed: at least one active administrator must remain in the system. | create another administrator first |
| Operation not allowed: you cannot remove your own administrator role, disable or delete your own account. | another administrator has to do it |
| The rules have changed since they were read. | reload and repeat the change |
| Conflicts with listener ... | the port is used by another [listener](wiki:listeners) |
| Bind address must be an IP address (host names are not allowed). | type the number |
| Object group ... does not exist. | create the [object group](wiki:object-groups) |
| NOT is not supported. | write a rule for what should match |

## Relay

| Message | Meaning |
| --- | --- |
| Send blocked: external relay and delivery are disabled. | switch on [relay](wiki:relay) |
| Send blocked: no relay rules are defined. | add a [rule](wiki:relay-rules) |
| Relay rules do not allow sending to: ... | no Forward rule for these addresses |
| Send blocked: a matching rule has no target server. | complete the rule |
| Relay target ... is this server's own SMTP listener. | choose another server; it would be a loop |

## Folders, rules, import and export

| Message | Meaning |
| --- | --- |
| A folder with this name already exists here. | other name |
| System folders cannot be renamed or moved. | only own folders can |
| Move to folder and delete cannot be combined in one rule. | use one of them |
| Only .eml and .msg files can be imported. | other file types are not possible |
| You have no export permission. Ask an administrator for EXPORT_* access. | see [Export permissions](wiki:export-permissions) |
| Template limit reached. | delete an old template |

## Codes of the web server

| Code | Meaning |
| --- | --- |
| 400 | wrong input; the answer names the field |
| 401 | not signed in, or a cookie outside the panel |
| 403 | role or permission is missing, or only a browser session is allowed |
| 404 | does not exist **or** you may not see it |
| 409 | conflict: changed by somebody else, name in use, blocked by relay rules |
| 413 | file too large |
| 429 | too many requests; wait the seconds in `Retry-After` |
| 503 | the database cannot be reached |

## Exit codes

See [Command line](wiki:command-line#commands) and [MSI reference](wiki:msi-reference).
