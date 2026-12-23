---
title: Read, unread and important
summary: Mark messages; what is personal and which permission it needs.
order: 60
keywords: read, unread, flag, category, mark all, przeczytane, nieprzeczytane, oznaczanie, ważne
related: message-list, mail-rules, users, imap-server
features: UI.read_state, ACL.read_state_and_folders, IDEM.mark_read
where: envelope buttons and right-click menu
access: permission "Can mark messages as read"
requires: nothing
status: verified
---
The read state is personal: if you mark a message as read, it stays unread for the others.

## Step by step

1. Choose a message or tick several.
2. Press the open envelope (read) or the closed envelope (unread).
3. The double tick marks all messages of the mailbox as read.

A message that stays open for about two seconds becomes read by itself.

## Options and defaults

| Mark | Set by |
| --- | --- |
| Read | you, a [mail rule](wiki:mail-rules), a mail program over IMAP |
| Important (flag) | a mail rule, a mail program over IMAP |
| Category | a mail rule |

New messages are unread, not important and have no category.

## Example

A mail rule marks reports of the night as read, so that the number next to the Inbox shows only messages that need attention.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| The buttons are grey | ask an administrator for the permission |
| A message becomes read by itself | it was open for two seconds; mark it as unread again |

## Limitations

The panel has no button for the flag and the category. They appear as columns of an [export](wiki:export-formats#columns-of-csv-and-xlsx) and as flags over IMAP.

## Security

The read mark is not a proof that somebody read a message. The [read log](wiki:read-log) records who opened it.
