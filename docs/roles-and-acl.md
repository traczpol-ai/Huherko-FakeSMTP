# Roles, users and ACL rules

## Roles

| Role | Sees | Can |
|---|---|---|
| **Administrator** | all messages, mailboxes, SMTP sessions, the server log | everything: users, rules, settings, listeners, relay, import, audit, diagnostics, turning off HTML sanitization |
| **User** | only messages within their ACL scope | read; mark as read and delete **only when an administrator grants the permission**, and only within the scope |

One role per account. Detailed User permissions (owner decision no. 1), off by default:

- `CanMarkMessagesRead`: marking as read (Web: `markRead`, `markAllRead`; IMAP: `\Seen`).
- `CanViewAllRecipients`: visibility of all recipients from the SMTP envelope (BCC and recipients delivered to other
  people) in the list, the view, search and sorting. Off by default: a User sees from the envelope only the addresses
  from the To/Cc headers and their own addresses from `RECIPIENT_EMAIL` rules. The permission also decides about the
  `Bcc` and `Resent-Bcc` headers of the message (ADR-091): without it they are left out of the message view, the source, the download, the
  exports, IMAP and POP3; the stored message is not changed. A change is audited (`user.updated`) and invalidates sessions.
- `CanDeleteMessages`: deleting (Web: `DELETE`, `DELETE *`; IMAP: `\Deleted`; POP3: `DELE`, when `Pop3DeleteEnabled`).

The "read" state and deletion are **global** for a message (decision no. 2): deletion by one user
removes the message for the others who can see it too.

## Account management (Users tab, `api/admin/users`)

- The Administrator creates an account with a temporary password; the account must change it at first sign-in
  (`MustChangePassword`). The same after a password reset. The server never returns or logs passwords.
- Changing the role or permissions, disabling the account or resetting the password invalidates existing sessions from the next request
  (new `SecurityStamp`); IMAP/POP3 check the account on every command.
- Protection: you cannot take away your own role, disable or delete yourself, or demote/disable/delete the last
  active administrator.
- Passkey requirement (ADR-076): the Edit dialog has "Require a passkey" for local User accounts (not administrators); "Reset passkeys" removes a user's
  passkeys. See [passkeys](passkeys.md). API tokens, IMAP, POP3 and SMTP are not affected.
- Default mailbox (ADR-079): the Edit dialog sets the mailbox that receives mail sent with the account's SMTP login (when
  "Deliver messages to sending user's default mailbox" is on) and the mailbox an administrator sees over IMAP/POP3. It replaces
  the old Settings > Users list; entries still in that list can be imported with "Import legacy SMTP users".
- Unlocking an account after 5 failed sign-ins: the "Unlock" button or waiting 5 minutes.

## User groups (`api/admin/user-groups`, ADR-053)

An administrator can create groups, put users in them and give the group the same three permissions as an account (mark as read, delete, view all recipients). A user's effective permission is the account flag **or** the flag of any enabled group they belong to; a disabled group grants nothing, and removing a user from a group (or deleting the group) takes the permission away immediately for new requests. Group changes are audited as `user_group.*`.

## Access rules ("Access rules" button, `api/admin/users/{id}/access-rules`)

A user without rules sees nothing. Rules do not apply to the Administrator. The editor in the UI is one group of rules
combined with **OR**; the API also accepts the full model (AND/OR groups, nesting up to 4 levels).

| Type | Value | Matches when |
|---|---|---|
| `RECIPIENT_EMAIL` | `alice@company.com` | the address was an envelope recipient (RCPT TO) **delivered to this copy** of the message (BCC too) |
| `ENVELOPE_SENDER` | `robot@build.company.com` | envelope sender (MAIL FROM) |
| `HEADER_FROM` | `ceo@company.com` | first address of the From header |
| `SENDER_DOMAIN` | `company.com` or `@company.com` | sender domain from the envelope **or** from the From header (decision no. 3), without subdomains |
| `SOURCE_IP` | `192.0.2.10`, `2001:db8::10` | IP address of the SMTP client |
| `SOURCE_IP_SUBNET` | `10.20.0.0/16` | client IP in the subnet (canonical form only; `10.20.1.7/16` is rejected with a hint) |
| `SMTP_LISTENER` | `2526` or `10.0.0.5:2526` | the message arrived on this port (and address) |

Rules:

- Values are normalized like message data: lower case, IDN in Unicode, IPv4-mapped = IPv4. No wildcards
  or regular expressions (`*` is an ordinary character). A recipient domain is handled with a rule for specific addresses or with routing
  to a mailbox plus a rule on the sender/listener.
- A value that is not in the message data (for example an imported `.eml` has no real envelope, IMAP APPEND has no
  SMTP connection) does not match a rule of that type. An imported `.eml` matches `HEADER_FROM` and the domain from the header.
- A rule change takes effect from the next Web request or the next IMAP/POP3 command, without signing out; an open user panel
  refreshes the list by itself. In IMAP the UIDVALIDITY of the virtual INBOX changes.
- "Preview what the user sees" shows the count, unread, mailboxes and the 10 newest messages for rules that are
  saved or only being edited (without saving). The preview uses the same filter as enforcement.
- Saving replaces the user's whole rule tree in one transaction; `expectedVersion` protects against overwriting
  another administrator's changes (409).

## How the scope works in each channel

| Channel | User | Administrator |
|---|---|---|
| Web UI / API (cookie or API token) | lists, counters, search, mailboxes and folders only with messages in scope; a message outside the scope on any `{id}` endpoint = **404 as if it did not exist** | everything |
| IMAP | account from the database (`LOGIN`); one virtual `INBOX` folder with all messages in scope (from all mailboxes); APPEND, COPY, CREATE/DELETE/RENAME = `NO [NOPERM]` | mailbox as in upstream (`Default`), all folders and operations |
| POP3 | account from the database (`USER`/`PASS`); maildrop = the scope at sign-in time; `DELE` off by default | INBOX of the `Default` mailbox |
| SignalR (panel refresh) | message events only to users whose scope includes the message; session and log events only to administrators | all |
| SMTP sessions, server log | no access | full |

Consistency across channels is checked by the cross-cutting test `Acl/CrossChannelAclMatrixTests` (every rule type, the same messages
through Web, IMAP, POP3 and SignalR, IDOR on every endpoint).

## For the user

- You sign in to the panel, IMAP and POP3 with the same login and password. You change the password in the "Change password" menu.
- For scripts and CI, create a token in the "API tokens" menu (shown once) and send it in the header
  `Authorization: Bearer <token>`, for example `curl -H "Authorization: Bearer $TOKEN" http://127.0.0.1:5000/api/messages`.
  A token sees the same as you (role, permissions, rules). Without a cookie no antiforgery header is needed.
  It cannot manage accounts, rules or tokens, or change the password. Revoke an unused token ("Revoke");
  an administrator sees the tokens of every account (Settings → API tokens, or Users → API tokens per account) with only the first three and last three characters of each, and can revoke them. The administrator also sets the token length (64 to 128) and the maximum and default lifetime (at most 365 days) there (ADR-077).
- When an administrator has granted you the delete permission, you can select many messages in the list and delete them
  at once (**Delete (N)**, `POST /api/messages/bulk/delete`). Only messages in your scope are deleted
  ([details](api-send-import-bulk.md)).
- In a mail client you see one INBOX folder. You cannot create folders or upload messages.
- If you do not see a message you expect, ask the administrator to check the rules ("Preview").
- The **To** column, the BCC field and "Delivered to" show from the SMTP envelope only the addresses that are in the To/Cc headers
  of the message, plus your own addresses (from `RECIPIENT_EMAIL` rules). The other recipients, including hidden ones (BCC), are
  invisible, also in search and sorting. A `Bcc` header in the message itself is left out of the source, the download, the exports,
  IMAP and POP3 as well. An administrator can grant the "Can see all recipients" permission.

## Text expressions (ADR-054)

The access rules dialog has an **Expression editor**. Rules are written as `TYPE = value`, combined with `AND`, `OR` and parentheses (AND binds stronger than OR), for example:

```
(RECIPIENT_EMAIL = "alice@example.com" OR SENDER_DOMAIN = example.com) AND SOURCE_IP_SUBNET = 10.0.0.0/8
```

`NOT` is not supported (rules only grant access). Values are validated exactly like form rules; an error shows its position and nothing is saved. **Validate and test** checks the expression on a sample message (envelope sender, From header, recipients, client IP, listener port) with the same matching code as the real message filter and shows the normalized expression. **Apply expression** replaces all rules of the user.

API: `GET/PUT api/admin/users/{id}/access-rules/expression`, `POST api/admin/access-expressions/test` (administrator, browser session).

## Object groups (ADR-055)

The **Object groups** tab of the main menu manages named lists of e-mail addresses, domains, or IP addresses and CIDR ranges (one kind per group; duplicates are rejected). A rule refers to a list with `$name`, for example `RECIPIENT_EMAIL = $staff`, `SENDER_DOMAIN = $partners` or `SOURCE_IP = $office`. Kinds must match the rule type (SMTP_LISTENER cannot use groups). A change of a list applies to all rules that use it at the next request. A group that is used by rules cannot be deleted or renamed. A missing or empty group matches nothing.

API: `api/admin/acl-objects` (list, get, create, update, delete; administrator, browser session).

## Rules for user groups (ADR-056)

The **Access rules** button of a user group (**User groups** tab) edits rules that apply to every member of the group, written as a text expression (same syntax as above, including `$object` groups). A member sees a message when it matches their own rules **or** the rules of any enabled group they belong to. A disabled group, a user who is no longer a member, or a group without rules grants nothing. Rules only grant access; there is no explicit "deny" rule.

API: `GET/PUT api/admin/user-groups/{id}/access-rules` and `.../access-rules/expression`.


## Per-user read state, folders and delete (ADR-058)

- Read state, important flag and the folder a message is in are individual. Marking a message read, moving it or deleting it changes only your own view; other users with access keep their own state and location.
- Every user has Inbox, Drafts, Sent Items, Deleted Items, Junk Email and Archive plus any folders and subfolders they create (Folders button in the message list). Move and copy never duplicate the message.
- Delete removes the message from your mailbox: the first time it goes to Deleted Items, the second time (from Deleted Items) it disappears from your view. It stays for everybody else.
- Delete from server permanently removes the message for all users. It needs the `DELETE_MESSAGE_FROM_SERVER` permission (the account or group option "Can delete messages"), asks for confirmation and is written to the audit log.

### IMAP and POP3 (ADR-059)

For user accounts IMAP lists the same folders as the web UI (INBOX, Drafts, Sent Items, Deleted Items, Junk Email, Archive and your own folders, with special-use attributes). `\Seen` and `\Flagged` are personal. `\Deleted` followed by EXPUNGE moves the message to Deleted Items and, from there, removes it from your view only. CREATE, RENAME, DELETE and COPY work on your own folders. POP3 `DELE` (if enabled by the server option) removes the message from your own Inbox only. Administrator sessions keep the mailbox view and physical deletes.

## Imported messages and sharing

A user who imports an `.eml` or `.msg` file owns that message. Besides ACL rules, a message can be visible through explicit grants to users and user groups. The owner (and administrators) add and revoke these grants at any time (see ADR-089); grants never apply to mail received over SMTP, whose access stays rule based. Recipients of a share cannot share further, and hidden (Bcc) recipients are removed from imported messages.
