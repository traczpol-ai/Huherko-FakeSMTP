---
title: IMAP server
summary: Read captured mail with a mail program; folders and flags are the same as in the panel.
order: 90
keywords: imap, 143, 993, folders, outlook, thunderbird, program pocztowy, foldery
related: mail-clients, pop3-server, mail-tls, folders, listeners
features: IMAP.login_list_fetch, IMAP.bad_credentials, IMAP.secure_required_default, IMAP.starttls
where: Settings, IMAP Server
access: every account reads its own mail; only an administrator changes the server
requires: an account with a permanent password, or an API token
status: verified
---
IMAP keeps the messages on the server. Read marks and folders are the same in the mail program and in the panel.

## Step by step

1. An administrator opens Settings, **IMAP Server**, sets port and TLS mode and presses **Save**.
2. Each person adds the account in the [mail program](wiki:mail-clients).
3. The folders of the panel appear: Inbox, Drafts, Sent Items, Deleted Items, Junk Email, Archive and the own folders.

## Options and defaults

| Option | Default | Setting |
| --- | --- | --- |
| Port, empty = off | 143; off in the Windows installer | `ServerOptions:ImapPort` |
| TLS mode | None | `ServerOptions:ImapTlsMode` |
| Require Secure Connection | on; matters only with a TLS mode | `ServerOptions:ImapSecureConnectionRequired` |
| Anonymous access | off | `ServerOptions:ImapAllowAnonymous`, not in the panel |

| Action in the mail program | Effect |
| --- | --- |
| Mark as read | only for you; needs the permission "Can mark messages as read" |
| Flag | only for you |
| Delete and expunge | moves the message to Deleted Items; there it disappears from your view |
| Move, copy, create a folder | works in your own folders |

## Example

```bash
openssl s_client -quiet -connect mail-test.example:993
a1 LOGIN alice "correct horse battery staple"
a2 SELECT INBOX
a3 LOGOUT
```

## Problems and fixes

| Problem | Fix |
| --- | --- |
| Login fails | wrong password, locked or disabled account, temporary password, or a [passkey](wiki:passkeys) is required: use an API token with OAuth2 |
| `LOGIN` is refused before the password is checked | the listener demands encryption: use STARTTLS |
| The Inbox is empty | no access rule matches, or your mail rules moved the messages |
| All messages are downloaded again | the access rules or the permission for hidden recipients changed |

## Limitations

- Administrators see the mailbox set as their **Default mailbox** instead of personal folders of all mail.
- Changed access rules apply to the next command. A disabled account stays connected but sees nothing.

## Security

Without TLS the password travels in readable form. Reading over IMAP is recorded in the [read log](wiki:read-log).
