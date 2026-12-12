# User guide

This guide describes what you can do in the web interface as a signed-in user. Features depend on the permissions your administrator gave you; a button that is missing usually means a missing permission.

## Signing in

Open the web address of the server and sign in with your user name and password. If your organisation enabled Microsoft Entra ID, use the "Sign in with Microsoft" button. After a password reset you may be asked to choose a new password before anything else works. Use "Sign out" in the user menu (top right) when you are done.

![Sign-in page](wiki/login.png)

## Reading messages

The Messages tab shows the messages you are allowed to see. What you see is decided by access rules your administrator maintains; two users can see different messages on the same server.

- Click a message to read it. The tabs of the message view show the rendered body, the plain text, the raw source, headers, attachments and checks.
- Use the search box to filter by sender, recipient or subject text. The paging control moves between pages.
- Read state, flags and categories belong to you only: marking a message read does not change what others see.
- Right-click a message for the context menu: open, mark read or unread, move to a folder, copy to a folder, archive, delete, restore, download as EML or MSG, create a mail rule from the message, export.
- Tick the checkboxes to select several messages; the menu then applies to all of them.

![Message list](wiki/messages.png)

## Folders

You have your own folders (Inbox, Archive, Deleted Items and folders you create, including sub-folders). They are shown as a tree on the left of the message list: click a folder to open it, use the arrows to expand sub-folders, and the number next to a folder is its unread count. Right-click a folder for New subfolder, Rename and Delete (system folders cannot be renamed or deleted). Drag messages from the list onto a folder to move them (hold Ctrl to copy); if several messages are ticked, all of them move. The Folders button still opens the folder dialog.

![Folder tree](wiki/folder-tree.png)

 Deleting a message moves it to Deleted Items for you only. Deleting it from Deleted Items removes it from your view. Removing a message for everyone (global delete) needs a separate permission and a confirmation.

## Mail rules

Rules move, copy, flag or categorise your messages automatically when they arrive. Open the Rules dialog to create a rule: choose conditions (sender, sender domain, recipient, subject, body, with contains, equals, starts with or ends with) and actions (move to folder, copy to folder, mark read, mark important, assign category, delete from my mailbox). You can test a rule on your latest messages before saving it and run it on existing messages. The context menu item "Create rule from message" pre-fills a rule.

## Importing messages

Use Import to bring `.eml` and `.msg` files into the server. You choose who may see the imported messages (users and groups) and the folder they land in. Without a selection only you and the administrators see them. Each file is checked; a bad file never stops the others.

## Exporting messages

Use the Export button above the message list, or Export in the right-click menu. The wizard has six steps: Format, Scope, Fields, Options, Summary and Export.

![Export wizard](wiki/export.png)

1. **Format**: EML or MSG (a ZIP with one file per message), CSV, XLSX, PDF or PST. Only the formats you have permission for are offered.
2. **Scope**: the selected messages, the current folder (with or without sub-folders), the search results or everything you may see. An optional date range narrows it.
3. **Fields** (CSV and XLSX): choose and order the columns.
4. **Options**: CSV separator, BOM and header; XLSX sheet per folder; PDF layout, headers, title page, table of contents, page numbers and attachments; PST file size. You can save the settings as a template.
5. **Summary** and **Export**: the export runs in the background. The last step shows progress, lets you cancel, and offers the download when it is ready.

Files stay on the server for a limited time (24 hours by default) and only you can download them. CSV and XLSX cells that start with `=`, `+`, `-` or `@` are protected so a spreadsheet cannot run them as formulas. PDF files show HTML messages as plain text; PST files are meant for Outlook but opening them in Outlook has not been confirmed by the project's tests.

## API tokens

Open "API tokens" in the user menu to create a token for scripts. A token has the same access as your account. Copy it when it is shown; it cannot be displayed again. Delete tokens you no longer use. To call the API from another system, use a token in the `Authorization: Bearer` header (not your browser session); the API browser tab shows copy-ready curl, PowerShell, Python, JavaScript and C# examples for each request.

## Name and logo of this instance

The header, sign-in page and browser tab show the name and logo that the administrator chose for this instance. This does not change how the application works.

## Changing your password

Choose "Change password" in the user menu.

## Help inside the application

Small "?" links next to some dialogs open the matching part of this wiki. The API browser (user menu) lets you try the server's REST API with your own session.

## About the screenshots

The screenshots in this wiki were taken from the real user interface served by the built application files, with made-up sample data (the server calls were answered by a test script, not by a live server). Your own screen shows your own data and may differ in small details, such as the connection banner at the top.
