---
title: Read log
summary: Who opened, listed, downloaded or exported which messages.
order: 40
admin: true
keywords: read log, access log, privacy, dziennik odczytów, kto czytał, prywatność
related: audit-log, retention, log-files
features: OBS.read_log
where: Monitoring, Read log
access: Administrator
requires: nothing
status: verified
---
The read log records the reading of messages by every account, also by administrators, in the panel, API, IMAP, POP3 and exports.

## Step by step

1. Open **Monitoring**, **Read log**.
2. Filter by reader, message, mailbox or period.
3. Press **CSV** to save the filtered list.

## Options and defaults

| Column or filter | Meaning |
| --- | --- |
| Kind | `view` opened, `list` seen in a list, `fetch` loaded by a mail program, `export` exported |
| Channel | Web, API, IMAP, POP3 |
| Scope | marks reading by administrators outside their own access rules |
| Reader, Mailbox, Folder, Subject or sender, Recipient, Message ID, IP | contains the text |
| days, From, To | by default the last day |

Repeated reading of the same message by the same account within 10 minutes gives one entry. A list gives one entry for each folder in 10 minutes.

## Example

"Who has read the message with the password?": type the subject and choose the kind `view`.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| Old entries are missing | they are deleted together with the [audit log](wiki:retention) after 365 days |
| Too many entries of the kind `list` | filter by `view` |

## Limitations

- An entry shows that the message was sent to the program of the reader, not that a person read it.
- The CSV file has at most 50,000 lines.

## Security

The log contains subjects and addresses but no content. Its export is recorded as `audit.read_log_exported`.
