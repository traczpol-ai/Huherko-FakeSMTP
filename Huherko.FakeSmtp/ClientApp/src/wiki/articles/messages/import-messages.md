---
title: Import messages
summary: Bring EML and MSG files into the server and choose who sees them.
order: 90
keywords: import, eml, msg, outlook, upload, importowanie, wczytywanie plików
related: share-messages, export-messages, access-rules, api-messages
features: UI.import_share, UI.eml_import_to_mailbox
where: tab Messages, Import
access: everybody; "Import to mailbox" only for administrators
requires: files of the type .eml or .msg
status: verified
---
## Step by step

1. Press **Import** and choose one or more files.
2. If others should see the messages, choose users or user groups. Without a choice only you and the administrators see them.
3. Choose one of your folders. Without a choice the messages go to your Inbox.
4. Press **Import**. The window shows the result of every file. A broken file does not stop the others.

### Import to mailbox

An administrator can also press **Import to mailbox**. These `.eml` files go into the mailbox that is open, and the [access rules](wiki:access-rules) decide who sees them, as for received mail.

## Options and defaults

| Limit | Value |
| --- | --- |
| Size of a file | 25 MB |
| Files in one import | 100 |
| Users, groups | 200, 50 |

## Example

A customer sends an `.msg` file with a layout problem. Import it, share it with the group "Frontend" and look at the tab [Analysis](wiki:analyse-html).

## Problems and fixes

| Problem | Fix |
| --- | --- |
| "The file is larger than 25 MB." | remove large attachments or send the message over SMTP |
| "Malformed MIME message. No headers found" | the file is not an e-mail; save it again from the mail program |
| A colleague does not see it | [share](wiki:share-messages) the message |

## Limitations

- An imported message has no envelope and no sending computer. Access rules for envelope, IP address or listener do not match it.
- Hidden recipients (`Bcc`) are removed at the import.
- Import does not start the relay.

## Security

The import is recorded as `message.imported`. An imported file can pretend any sender, so do not use it as evidence.
