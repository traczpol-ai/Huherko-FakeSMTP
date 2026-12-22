# User guide

This guide describes every function of the web interface that a signed-in user can use. What you can do depends on the permissions your administrator gave you; a button that is greyed out or missing usually means a missing permission. Parts that only administrators can use are described in the [Administrator guide](#/wiki/admin). Settings for mail programs are in [Mail clients](#/wiki/clients), the REST API is in the [API guide](#/wiki/api).

Statements in this wiki were checked against the source code of the application. Where something could not be confirmed in a real environment, the text says so ("not verified").

## Overview of the screen

After signing in you see one page with these parts:

- **Header**: the logo and version, a switch for dark mode (sun/moon button), the connection status to the server (live updates arrive over SignalR; a banner appears when the connection is lost and the page reconnects by itself), the server status and the user menu (round button with three dots).
- **Tabs**: ordinary users see **Messages**, **Wiki** (this guide) and **API browser**. Administrators see more tabs (see the Administrator guide).
- **Messages tab**: the message list on the left and the selected message on the right. The border between them can be dragged.

The user menu contains:

| Item | What it does |
| --- | --- |
| API (Swagger) | opens the Swagger page of the REST API |
| API browser | opens the API browser tab, the built-in tool to try the REST API ([API guide](#/wiki/api)) |
| Wiki (user guide) | opens the Wiki tab on this guide (administrators also get the administrator guide) |
| Help | opens the project help page |
| Report a problem | opens the page for reporting a problem |
| About | version and licence information |
| Change password | change your own password |
| API tokens | create tokens for scripts |
| Sign out | ends your session |

![Message list](wiki/messages.png)

## Signing in

1. Open the web address of the server (for example `http://127.0.0.1:5000` on the server itself).
2. Type your user name and password and press **Sign in**.
3. If your organisation enabled Microsoft Entra ID you also see **Sign in with Microsoft**. The button is shown only when the administrator turned Entra ID on. Your account must have been linked to your Microsoft account by an administrator; otherwise the page says "Microsoft sign-in was not completed. Ask an administrator to link your account."

![Sign-in page](wiki/login.png)

Things to know:

- The web interface and the whole API always require sign-in.
- A session lasts 8 hours and is renewed while you work (sliding expiry). It ends when you press **Sign out**, when an administrator disables your account or changes your role, permissions or password.
- **Lock-out**: five failed attempts in a row lock the account for 5 minutes (one counter for web, IMAP and POP3). An administrator can unlock it earlier.
- The error message for a wrong password is deliberately the same as for an unknown user or a locked account, so it does not reveal which one happened.
- If the administrator turned off password sign-in for users (Entra ID setting), the page answers "Password sign-in is disabled. Use Microsoft sign-in." Administrators can always sign in with a password.
- If there is no administrator yet, the page says so and points to the setup page (see the Administrator guide, "First administrator").

### Passkey (second factor)

If an administrator requires a passkey for your account, signing in has two steps: your password, then your passkey (Windows Hello, Microsoft Authenticator, a password manager, your phone or a security key; your device asks for your fingerprint, face or PIN). The first time you only have the password, so the page "Set up a passkey" opens: give the passkey a name and press **Register passkey**. Afterwards use **Passkeys** in the user menu to add another one (register at least two) or remove one; you cannot remove your last one while the requirement is on. Lost your device? Ask an administrator to reset your passkeys. Only device-bound passkeys are accepted (Windows Hello, Microsoft Authenticator on your phone, a security key); a passkey that your provider syncs between devices (iCloud Keychain, Google Password Manager, most password managers) is refused, and one registered earlier stops working: register a device-bound one and remove the old one. Passkeys work only over HTTPS (or on localhost) and only under the address used to register them. IMAP, POP3, SMTP and API tokens do not use passkeys.

### Forced password change

An account with a temporary password (new account, or after a reset by an administrator) must choose a new password before anything else works. The page asks for the current password, the new password and its confirmation. Until you do, the server rejects every other request.

## Name and logo of this instance

The header, sign-in page and browser tab show the name and logo that the administrator chose for this instance. This does not change how the application works.

## Changing your password

Choose **Change password** in the user menu. Enter the current password, the new password and its confirmation.

The password policy: 12 to 256 characters, no leading or trailing spaces, no trivial passwords or simple sequences or repetitions, and the user name must not be part of the password. The same password is used for the panel, IMAP and POP3. An administrator never sees your password.

Changing the password ends your other web sessions. API tokens stay valid (revoke them separately if you suspect a leak).

## Reading messages

The Messages tab shows the messages you are allowed to see. What you see is decided by access rules your administrator maintains, so two users can see different messages on the same server. A message outside your scope behaves as if it did not exist.

### The message list

Columns: received date, sender, recipients ("To" or "Delivered to"), subject, attachment indicator and relay indicator. Click a column header to sort (ascending or descending). Unread messages are shown in bold. The paging control below the list moves between pages; the page size is set in Settings (User Settings) by administrators and defaults to the server's client option.

Details about recipients: from the SMTP envelope you see only addresses that appear in the To or Cc headers of the message plus your own addresses, unless an administrator gave you the permission "Can see all recipients (incl. BCC)". Hidden recipients are also invisible in search and sorting, and a `Bcc` header is left out of the source, the download, the exports and your mail client. If an administrator changes this permission, your mail client downloads the messages again.

### Toolbar of the list

| Button | Meaning |
| --- | --- |
| Compose | write and send a new message (administrators only, needs relay, see the Administrator guide) |
| Export | open the export wizard (see [Exporting messages](#/wiki/user?section=exporting-messages)) |
| Import | import `.eml` and `.msg` files (see [Importing messages](#/wiki/user?section=importing-messages)) |
| Import to mailbox | administrators only: import `.eml` files straight into the selected mailbox |
| Delete | move the selected messages to Deleted Items (from Deleted Items it removes them from your mailbox) |
| Move to | move or copy the selected messages to one of your folders |
| Folders | create, rename and delete your folders |
| Rules | your mail rules (shown once your folders exist) |
| Delete from server | permanently delete for all users; only with the "Can delete messages" permission |
| Relay | administrators only: forward the selected messages |
| Refresh | reload the list |
| Mark as read / unread / all read | envelope icons; only with the "Can mark messages as read" permission |
| Clear (x) | delete all messages of the mailbox; needs the "Can delete messages" permission |
| Mailbox selector | choose which mailbox you look at |
| Folder selector | a drop-down of your folders; it is shown only until your folders exist, after that the folder tree on the left replaces it |
| Search box and Filters | find messages (see Searching) |

### Selecting several messages

Where you may delete or are an administrator the list has a column of checkboxes. Tick the messages you want. Buttons that work on messages (Delete, Move to, Mark as read, Relay, Delete from server) then apply to all ticked messages and show their number, for example "Delete (3)". Without ticks they work on the message that is open. The selection covers the current page.

### Opening a message

Click a row. The right side shows the message with these tabs:

| Tab | Content |
| --- | --- |
| View | the rendered message. If the message has both HTML and plain text, sub-tabs HTML and Plain text are offered. Attachments are listed above the body. |
| Analysis | two checks of the HTML: **HTML Compatibility** (how mail clients support the used HTML and CSS) and **HTML Validation** (markup problems). Administrators can switch these checks off in Settings. |
| Source | the message source decoded as text |
| Headers | all headers of the message |
| Parts | the MIME structure as a tree; clicking a part shows its Preview, Headers, Source and Source (Encoded) |

Above the tabs are the message headers (From, To, Cc, Bcc, Subject). Click a line to expand a long list of addresses. Warnings (for example a relay error or a MIME parse error) appear as red banners.

Buttons on the message toolbar: **Download** saves the message as `.eml`; **MSG** saves it as an Outlook `.msg` file; **Reply** (with Reply All) and **Relay...** exist for administrators only. In dark mode a switch **Invert colours** appears; it controls whether the preview colours are inverted (see Dark mode).

**HTML safety.** The HTML body is sanitised on the server (scripts, active content and remote loading are removed) and shown in an isolated frame with a restrictive Content-Security-Policy. Only administrators can turn sanitising off, with the "Disable HTML message sanitisation" setting or a request parameter.

**Automatic read mark.** When you keep an unread message open for about two seconds it is marked as read, if you have the permission to mark messages as read.

### Searching

The **Search** box looks for the typed text in the subject, sender, recipients, body and attachment names (case-insensitive). The result is limited to messages you may see, in the selected mailbox and folder.

Press **Filters** to search by fields. All filled fields are combined with AND, and also with the text in the search box:

| Field | Meaning |
| --- | --- |
| From, To, Cc, Subject | text contained in that header |
| Message-ID | exact value |
| Received | a date range (from, to) |
| Source IP | IP address of the sending client, or a subnet such as `10.0.0.0/8` |
| SMTP listener | port or `address:port` the message arrived on |
| Attachments | with or without attachments |
| MAIL FROM, RCPT TO | envelope sender and recipient |

A badge on the button shows how many filters are active; **Clear filters** removes them. A wrong value (for example a bad IP address) shows the error under the field and nothing is searched.

### Context menu

Right-click a message (or one of several ticked messages) to open the menu:

| Item | Meaning |
| --- | --- |
| Open | show the message |
| Mark as read / Mark as unread | disabled without the permission |
| Move to, Copy to | choose one of your folders. Move and copy never duplicate the message itself, only your placement of it. |
| Archive | move to your Archive folder |
| Delete | as the Delete button |
| Restore | in Deleted Items: move back to Inbox |
| Download EML, Download MSG | for several messages a ZIP archive |
| Export... | open the export wizard for these messages |
| Create rule from message... | prefill a mail rule (one message only) |
| Details | sender, recipients, subject, date, attachments, state, folder and message id |

## Read state, flags and folders

Your own view of messages is individual:

- Read state, the important flag, categories and the folder a message is in belong to you only. Marking a message as read or moving it changes nothing for other users who can see the same message.
- Every user has the folders **Inbox**, **Drafts**, **Sent Items**, **Deleted Items**, **Junk Email** and **Archive**, plus own folders and sub-folders. The system folders cannot be renamed, moved or deleted.
- Folder names use `/` as the path separator in the API and in mail clients, for example `Projects/Alpha`.
- A new message that matches your access rules appears in your Inbox (unless one of your mail rules moves it).

### The folder tree

Your folders are shown as a tree on the left of the message list.

- Click a folder to open it; use the arrows to expand sub-folders. The number next to a folder is its unread count and the folder name is bold while it has unread messages.
- Right-click a folder: **Open**, **New subfolder...**, **Rename...**, **Delete folder** (system folders cannot be renamed or deleted).
- **New folder** under the tree creates a top-level folder.
- **Drag and drop**: drag messages from the list onto a folder to move them; hold **Ctrl** while dropping to copy instead. If several messages are ticked, all of them are dragged.

![Folder tree](wiki/folder-tree.png)

### Managing folders

Press **Folders** in the toolbar. The dialog lists your folders as a tree. Use **New folder** for a top-level folder, the plus button next to a folder for a sub-folder, the pencil to rename and the bin to delete. Limits: names up to 255 characters, nesting up to 8 levels, up to 500 folders per user, no two folders with the same name at the same level. A folder cannot be moved into itself. Deleting a folder moves its messages to Deleted Items.

## Deleting messages

There are three levels, from gentle to final:

1. **Delete** in a normal folder: the message goes to your **Deleted Items**. Nobody else is affected.
2. **Delete** in Deleted Items: the message disappears from your view. Other users with access keep it. You are asked to confirm. **Restore** (context menu) brings a message back from Deleted Items.
3. **Delete from server** (needs the permission "Can delete messages"): removes the message permanently for every user. It asks for confirmation and is written to the audit log.

If you have the permission you can also use **Clear (x)** next to the read buttons to delete all messages of the mailbox, which is also permanent and confirmed.

## Mail rules

Rules sort your own mail automatically when it arrives. They change only your own view (folder, read state, importance, category, removal from your mailbox) and use the same operations as doing it by hand, so they can never show you something outside your access.

Open **Rules** in the toolbar. The dialog lists your rules in priority order with columns On, #, Name, When and Then. Per rule you can edit, run it on existing messages, move it up or down (priority) and delete it.

### Creating a rule

Press **New rule** (or use "Create rule from message..." in the context menu, which prefills the sender, the sender domain or the subject).

1. **Name** (up to 100 characters).
2. **When a message matches**: choose **all conditions** or **any condition**.
3. Add conditions with **Add condition**. Each has a field (Sender, Sender domain, Recipient, Subject, Body), an operator (contains, equals, starts with, ends with) and a value (1 to 500 characters). Up to 10 conditions.
4. **Do**: add actions with **Add action**. Available actions: Move to folder, Copy to folder, Mark as read, Mark as important, Assign category (up to 50 characters, no comma), Delete (from my mailbox only). Up to 10 actions.
5. Options: **Stop processing more rules** (later rules are skipped when this one matched) and **Enabled**.
6. **Save**.

**Test on my mail** is a dry run: it checks the rule (even unsaved) against your latest messages and reports "N of the M latest messages match" without changing anything (the check looks at up to 2000 latest messages and shows a sample).

**Run on existing messages** (the play button on a saved rule) applies the rule to your latest existing messages.

Rules are applied in order of their number (priority). Up to 100 rules per user. If a rule points to a folder that no longer exists, that action is skipped and the rule shows a warning.

## Importing messages

Press **Import** to bring `.eml` and `.msg` files into the server.

1. Choose one or more files (each up to 25 MB).
2. Optionally pick **users** and **user groups** who should also get access. Without a choice only you and the administrators see the imported messages. Up to 200 users and 50 groups.
3. Optionally choose which of your folders the messages go to (default Inbox).
4. Press **Import**. Every file is checked on its own; a bad file never stops the others, and the dialog lists the result per file.

### Changing who can see an imported message later

Open an imported message and press **Share...**. The list shows who has access. You can give access to more users or user groups, and **Revoke** access of anyone except yourself; a revoke takes effect at once in the web interface, the API, IMAP, POP3 and exports. Only the person who imported the message (and administrators) can do this: people you share with cannot share it further, and mail received over SMTP follows the administrator's access rules and cannot be shared this way. Hidden (Bcc) recipients are removed from an imported message, so people you share with never see them; administrators still see the addresses in the envelope.

Imported messages have no real SMTP envelope. Access rules that look at the envelope or at IP addresses therefore do not apply to them; people see them through the access you granted in the dialog or through rules on the sender header and domain.

## Exporting messages

Use the **Export** button above the message list, or **Export...** in the right-click menu. The wizard has six steps: Format, Scope, Fields, Options, Summary and Export.

![Export wizard](wiki/export.png)

1. **Format**: EML or MSG (a ZIP with one file per message), CSV, XLSX, PDF or PST. Only the formats you have permission for are offered ("EXPORT_*" permissions are granted by an administrator; accounts created before the export feature keep EML and MSG). If you have no permission at all the wizard says so. A drop-down "Start from a template" appears when you saved templates.
2. **Scope**: the selected messages, the current folder, the current folder with sub-folders, the search results, or all messages available to you. An optional date range (by received date) narrows it. Users with the permission EXPORT_OTHER_USERS can choose another user's mailbox.
3. **Fields** (CSV and XLSX only): tick the columns and put them in order with the arrows. Defaults: Message-ID header, From, To, Cc, Subject, Sent, Received, Size, Folder, Read, Attachments. Other columns: Message ID, From e-mail, To e-mails, Bcc (envelope only), Flagged, Categories, attachment names, sizes and types, sender IP, sender domain, recipient domains, Relayed, Relayed to, Relay date, Relay error, Text body, HTML body.
4. **Options**: depends on the format.
5. **Summary**: shows format, scope, dates, number of columns and PDF settings, then **Export** starts the job.
6. **Export**: the job runs in the background. The step shows progress, lets you cancel, and offers the download when it is ready.

### Options per format

| Format | Options |
| --- | --- |
| EML, MSG | none; ZIP with one file per message, folders become directories |
| CSV | separator (comma or semicolon), UTF-8 with optional BOM (for Excel), column headers on or off |
| XLSX | column headers, separate sheet for each folder; sheets are split at the Excel row limit |
| PDF | one combined PDF or one PDF per message (ZIP); portrait or landscape; header of each message (From, To, Cc, Bcc, date), Message-ID, folder, export date; page numbers; title page and table of contents (combined only); attachments: list names and sizes, embed the files, or leave out |
| PST | maximum size of one PST file in MB (50 to 40000, default 2000); larger exports are split into several files in a ZIP |

At the bottom of the Options step you can save the settings as a **template** (name; administrators can tick **Global** so everybody sees it). Choose it next time in step 1.

### What to know about exports

- Only messages in your own scope are exported, and permissions are checked again while the job runs.
- Files stay on the server for a limited time (24 hours by default) and only you can download them; another user gets "not found".
- At most 100000 messages per job and two jobs run at the same time server-wide (defaults, set by the administrator); further jobs wait.
- CSV and XLSX cells that start with `=`, `+`, `-` or `@` are neutralised so a spreadsheet cannot run them as formulas.
- PDF: HTML bodies are reduced to plain text (no scripts, images or links); text uses an embedded font that covers Latin, Greek and Cyrillic characters, other characters (emoji, CJK) show as `?`. A combined PDF holds at most 2000 messages.
- PST: written by the server itself according to the public MS-PST specification. Reading the files with an independent tool (libpff) is tested automatically; opening them in Microsoft Outlook has **not** been verified. Not included: categories, RTF bodies, search folders. If Outlook complains, use EML or MSG instead and report it.
- MSG files were verified by reading them back, not in Outlook.

## API tokens

A token lets a script or a CI job call the REST API as you, without your password.

1. User menu, **API tokens**.
2. Type a **Name** (for example "CI pipeline", up to 128 characters) and **Expires in (days)**: 1 day up to the maximum the administrator allows (never more than 365; the default is also set by the administrator, 90 unless changed).
3. Press **Create token** and **copy the token immediately**: it is shown only once and cannot be displayed again.
4. Use it in the header `Authorization: Bearer <token>`.

The list shows name, a masked token (first three and last three characters), status, expiry and last use. **Revoke** deletes a token you no longer need.

The **API browser** tab shows, under every request, ready-to-copy examples for curl, PowerShell, Python, JavaScript and C#. They contain this server's address and the placeholder `fakesmtp_YOUR_API_TOKEN`: replace it with your token. Bodies of account, password, token, login and Entra requests are left out of the examples.

Rules: at most 20 active tokens per account. A token sees exactly what you see (your role, permissions and access rules). It cannot manage accounts, rules or tokens, cannot change your password and works for IMAP, POP3 and SMTP only as the OAuth2 (XOAUTH2) access token. Disabling or deleting your account revokes your tokens; a password change does not. Administrators can see and revoke tokens of every account.

## Dark mode and appearance

- The sun/moon button in the header switches dark mode. The default (follow system, dark or light) can be set in Settings, "User Settings" (administrators).
- In dark mode the preview colours are inverted by default so white mail does not glare. This changes how a message looks (a red logo can turn turquoise). The switch **Invert colours** on the message toolbar turns it off; the choice is remembered in your browser.

## Sending and reading with a mail program

You sign in to IMAP and POP3 with the same login and password as for the panel. Server addresses, ports, folder names and client settings are in [Mail clients](#/wiki/clients). An ordinary user cannot send mail from the panel: sending, replying and relaying are administrator functions.

## Help inside the application

Small "?" links in some dialogs open the matching part of this wiki. The search box at the top of the wiki's side bar searches all pages.

## Typical problems

| Problem | Likely cause and remedy |
| --- | --- |
| I do not see a message I expect | You only see messages that match your access rules. Ask the administrator to check them (the administrator can preview what you see). |
| "Mark as read" buttons are greyed out | You lack the permission "Can mark messages as read". |
| Delete from server is missing | You lack the permission "Can delete messages". |
| The export format I need is missing | Ask the administrator for the matching EXPORT_* permission. |
| I am locked out after typing a wrong password | Wait 5 minutes or ask an administrator to unlock the account. |
| The page asks for a new password | Your password is temporary; choose a new one. |
| A rule moved mail somewhere unexpected | Open Rules, check the order (lower number runs first) and "Stop processing more rules". Use Test on my mail before saving. |
| An export stays "Queued" | The server runs only a few exports at a time; wait or cancel it. |
| Messages in the browser look inverted | Turn off "Invert colours" on the message toolbar (dark mode only). |

## About the screenshots

The screenshots in this wiki were taken from the real user interface served by the built application files, with made-up sample data (the server calls were answered by a test script, not by a live server). Your own screen shows your own data and may differ in small details.
