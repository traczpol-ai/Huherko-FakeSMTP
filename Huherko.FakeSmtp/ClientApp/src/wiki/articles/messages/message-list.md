---
title: Message list
summary: Columns, toolbar, sorting, paging, selection and the right-click menu.
order: 10
keywords: list, toolbar, buttons, context menu, sort, paging, select, lista wiadomości, przyciski, menu kontekstowe, sortowanie, zaznaczanie
related: read-messages, search-messages, folders, read-state, delete-messages, export-messages
features: UI.message_list, UI.sort, UI.paging, PERF.list_scaling, TEST.volume
where: tab Messages, left side
access: everybody, for the messages of the own access rules
requires: nothing
status: verified
---
![Message list](wiki/messages.png)

## Step by step

1. Open **Messages**. An administrator chooses a mailbox above the list.
2. Click a folder on the left.
3. Click a message to open it on the right.
4. Right-click a message for all actions.

To work with several messages, tick the boxes at the left. The buttons then show the number, for example "Delete (3)". The boxes exist for administrators and for users who may delete. A selection covers one page.

## Options and defaults

### Columns

| Column | Meaning |
| --- | --- |
| Received | date and time of the arrival |
| From, To, Subject | click the title to sort; bold recipients are those to whom this copy was delivered |
| Arrow | the message was relayed |
| Paper clip | the message has attachments |
| Orange triangle | the message has warnings |

Unread messages are bold. The newest message is first. Below the list you change the page and the page size.

### Toolbar

| Button | Action | Visible to |
| --- | --- | --- |
| Compose | [write a message](wiki:compose-and-reply) | administrators |
| Export | [export messages](wiki:export-messages) | everybody |
| Import | [import files](wiki:import-messages) | everybody |
| Import to mailbox | [import into a mailbox](wiki:import-messages#import-to-mailbox) | administrators |
| Delete | to Deleted Items, see [Delete messages](wiki:delete-messages) | everybody |
| Move to | move or copy to a folder | everybody |
| Folders, Rules | [folders](wiki:folders) and [mail rules](wiki:mail-rules) | everybody |
| Delete from server | delete for all users | permission "Can delete messages" |
| Relay... | [send the message on](wiki:relay-messages) | administrators |
| Refresh | load the list again | everybody |
| Envelopes, double tick | mark as read, unread, all as read | permission "Can mark messages as read" |
| Clear (x) | delete **all** messages of the mailbox for everybody | permission "Can delete messages" |
| Search, Filters | [search](wiki:search-messages) | everybody |

### Right-click menu

| Entry | Action |
| --- | --- |
| Open | shows the message |
| Mark as read, Mark as unread | grey without the permission |
| Move to, Copy to | one of your folders |
| Archive | moves to your folder Archive |
| Delete, Restore | to Deleted Items and back to the Inbox |
| Download EML, Download MSG | several messages come as a ZIP file |
| Export... | opens the export for these messages |
| Create rule from message... | starts a mail rule with sender or subject filled in |
| Details | sender, recipients, date, state, folder and id |

## Example

To archive all messages of a finished test: search for the name of the test, tick the box in the title line, right-click a message and choose **Archive**.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| The list is empty | no access rule matches; ask an administrator to check the [preview](wiki:access-rules#preview) |
| A new message is missing | it is on the first page, or a mail rule moved it; check the counters of the folders |
| There are no boxes | you do not have the permission "Can delete messages"; use the right-click menu |

## Limitations

A selection does not go over several pages. For large amounts use [Export](wiki:export-messages) with a folder or a search as the scope.

## Security

The list contains only messages that you may see. A foreign message behaves as if it did not exist, also in the search and in the API.
