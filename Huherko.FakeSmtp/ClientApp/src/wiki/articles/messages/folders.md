---
title: Folders
summary: Create your own folders, move and copy messages, drag and drop.
order: 50
keywords: folder, move, copy, drag, archive, inbox, foldery, przenoszenie, kopiowanie, archiwum, przeciąganie
related: mail-rules, delete-messages, read-state, imap-server
features: ACL.read_state_and_folders, UI.mail_folders, IDEM.folders
where: tab Messages, folder tree and button Folders
access: everybody, for the own folders
requires: nothing
status: verified
---
Folders are yours alone. What you move is not moved for anybody else.

![Folder tree](wiki/folder-tree.png)

## Step by step

### Create a folder

1. Press **New folder** below the tree, or right-click a folder and choose **New subfolder...**.
2. Type the name.

### Move or copy a message

- Drag it onto a folder. Hold **Ctrl** while you drop it to copy it.
- Or use **Move to** in the toolbar, or **Move to** and **Copy to** in the right-click menu.

### Rename or delete a folder

Right-click it and choose **Rename...** or **Delete folder...**, or press **Folders** in the toolbar. The messages of a deleted folder go to Deleted Items.

## Options and defaults

| Property | Value |
| --- | --- |
| Folders of the system | Inbox, Drafts, Sent Items, Deleted Items, Junk Email, Archive; they cannot be renamed, moved or deleted |
| Length of a name | up to 255 characters |
| Depth | up to 8 levels |
| Number | up to 500 for each person |
| Separator in the API and over IMAP | `/`, for example `Projects/Alpha` |

The number next to a folder counts the unread messages. New mail arrives in the Inbox, unless a [mail rule](wiki:mail-rules) moves it.

## Example

Create `Projects` and below it `Alpha`. Then make a rule that moves all messages of `build.example.com` to `Projects/Alpha`.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| "A folder with this name already exists here." | choose another name; upper and lower case are the same |
| Rename and Delete are grey | it is a folder of the system |
| Messages disappeared from the Inbox | a mail rule or a mail program with IMAP moved them |

## Limitations

- A copy is a second place for the same message, not a second message.
- Folders cannot be shared with others.

## Security

Moving a message gives nobody access.
