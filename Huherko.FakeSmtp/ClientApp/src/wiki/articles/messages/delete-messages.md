---
title: Delete messages
summary: Deleted Items, removing from your view, and deleting from the server for everybody.
order: 70
keywords: delete, usuń, trash, restore, purge, usuwanie, kosz, przywracanie, kasowanie
related: folders, retention, users, pop3-server
features: UI.delete_message, IDEM.delete_message
where: Delete, Delete from server, Clear
access: everybody in the own view; "Can delete messages" for the server
requires: nothing
status: verified
---
There are two different ways to delete.

| | Delete | Delete from server |
| --- | --- | --- |
| Effect | only in your view | for **all** users |
| Undo | yes, from Deleted Items | no |
| Permission | none | Can delete messages |

## Step by step

### Delete in your view

1. Choose the messages and press **Delete**. They move to Deleted Items.
2. To bring one back open Deleted Items, right-click it and choose **Restore**.
3. **Delete** inside Deleted Items removes the message from your view for good. Others still see it.

### Delete from the server

1. Choose the messages and press **Delete from server**.
2. Confirm. The messages are gone for everybody.

**Clear (x)** in the toolbar deletes all messages of the mailbox that you may see, for everybody.

## Options and defaults

Old messages can be deleted automatically, see [Retention](wiki:retention). By default nothing is deleted.

## Example

A tester finished a test run and wants to hide 200 messages without disturbing the colleagues: search, tick all, **Delete**.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| "Delete from server" is missing | you do not have the permission |
| The message is still visible to a colleague | you deleted it only in your view |
| A deleted message has to come back | only a [backup](wiki:backup-and-restore) has it if it was deleted from the server |

## Limitations

- A person with whom an imported message was [shared](wiki:share-messages) cannot delete it from the server.
- Deleted Items is not emptied automatically.

## Security

Deleting from the server is recorded in the [audit log](wiki:audit-log) as `message.deleted` or `message.deleted_all`.
