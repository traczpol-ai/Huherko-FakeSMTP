---
title: How it works
summary: The parts of the program and the way of a message from the sender to the reader.
order: 30
keywords: architecture, flow, components, architektura, przepływ
related: smtp-processing, project-structure, access-rules, mailbox-routing
---
Everything runs in **one process**: the SMTP, IMAP and POP3 servers, the web panel, the REST API and the background jobs. The data is in one SQLite database file. No other service is needed.

## The way of a message

1. A program connects to an SMTP listener and sends a message.
2. The server checks limits, sign-in (when required) and the [validation expressions](wiki:smtp-expressions).
3. The message is stored in the database. Only then the sender gets `250`.
4. [Mailbox routing](wiki:mailbox-routing) decides in which mailbox the copy for each recipient is kept.
5. [Access rules](wiki:access-rules) decide which users see it. Administrators see everything.
6. The [mail rules](wiki:mail-rules) of each of those users file it in their own folders.
7. If relay is on, the [relay rules](wiki:relay-rules) decide in the background whether a copy leaves the server.
8. The open panels of those users update without a reload.

## Two questions, two mechanisms

| Question | Decided by | Set in |
| --- | --- | --- |
| Where is the message kept? | mailbox | Settings, **Mailboxes** |
| Who may see it? | access rules, user groups, sharing | **Access**, Users or User groups |

A mailbox gives nobody access, and an access rule does not move a message.

## Parts

| Part | Task | Article |
| --- | --- | --- |
| SMTP server | receives mail | [SMTP server](wiki:smtp-server) |
| IMAP and POP3 servers | give mail programs access to the same messages | [Mail programs](wiki:mail-clients) |
| Web panel | user interface in the browser, including this Wiki | [The screen at a glance](wiki:screen-overview) |
| REST API | the same functions for scripts; the panel uses it too | [API overview](wiki:api-overview) |
| Database | messages, accounts, rules, listeners and logs | [Data directory](wiki:data-directory) |
| Background jobs | retention, exports, relay, log files | [Retention](wiki:retention) |
