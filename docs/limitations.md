# Known limitations

State after stage 15 (2026-12-04), with later updates. Items marked **[open]** have a proposal in the
[Security report](security-report.md#open-items).

## Access and data

- **[fixed, O1] Envelope recipients.** A User without the `CanViewAllRecipients` permission sees from the envelope only the addresses
  from the To/Cc headers and their own (ADR-037). A `Bcc:` header that the sender put in the message itself is shown only with
  that permission too, in every channel (ADR-091). A copy that a mail client downloaded earlier stays in that client, and `Bcc`
  headers inside an attached message (`message/rfc822`) are not removed.
  Messages from before the update are backfilled at startup; until then a User sees only their own addresses.
- **[fixed, O2] API tokens** (owner decision no. 4, ADR-042): `Authorization: Bearer fakesmtp_...`, issued
  in the "API tokens" menu. Limitations: validity of at most 365 days (no indefinite tokens; the administrator can lower the maximum, ADR-077), length 64 to 128 characters set by the administrator, at most 20 active per
  account, no scopes narrower than the account (token = the owner's full scope), a token does not manage accounts, ACL rules,
  tokens or the password. In IMAP, POP3 and SMTP a token works only through `XOAUTH2`, not as a password. A password change does not invalidate tokens (disabling
  the account, deleting the account or "Revoke" does).
- Read state, important flag, folder and deletion are individual for every account (ADR-058, replaces decision no. 2). "Delete from
  server" (permission `DELETE_MESSAGE_FROM_SERVER`) and the retention limits remove the message for everybody.
- There is no "recipient domain" rule and no wildcards (ADR-006); the UI editor is one OR group (the full model through the API).
- Messages from `.eml` import and IMAP APPEND have no real envelope or SMTP connection, so envelope, IP and listener
  rules do not see them.
- The upstream `PunyCodeReplacer` corrupts IDN domains with a hyphen in the ACE label in old messages
  (from before the fork); new messages have correct ACL fields.
- SMTP sessions and the server log are visible only to the Administrator (the session log covers the whole connection, other people's messages too).

## Authentication and sessions

- **[partial, O3] SMTP AUTH:** accounts from the database work (PLAIN and LOGIN, the same lockout as Web/IMAP/POP3; ADR-040).
  The deprecated `ServerOptions.Users` list (plain-text passwords in the file) still works for logins that are not
  in the database, and diagnostics warn while it contains passwords. CRAM-MD5 works only for that list (it needs a plain-text
  password). SMTP accepts mail without authentication by default (`AuthenticationRequired=false`).
  Since ADR-079 the list has no editor in the panel; Access > Users offers "Import legacy SMTP users" to turn the entries into accounts.
- **[O5, warning] IMAP/POP3 without TLS:** the default IMAP and POP3 listeners have no TLS (as in upstream; enabled by default
  on ports 143 and 110 and reachable from the network because `AllowRemoteConnections=true`), so account passwords (the same as for
  the panel) travel in clear text if a client connects from the network. The defaults were not changed (changing them
  would break existing installations); instead the startup log and diagnostics warn about every such listener
  (ADR-041). Remedy: an additional listener with TLS and turning off the default one (empty `ImapPort`/`Pop3Port`,
  in the Windows installer `-DisableImap`/`-DisablePop3`), binding to 127.0.0.1, or a firewall limited to a trusted network. In the
  Windows installer IMAP and POP3 are off by default.
- A stolen session cookie is valid until that session is signed out, 8 h of inactivity, or a `SecurityStamp` change
  (password, role, permissions, account disabled). Since O8 signing out invalidates the session on the server (ADR-038).
  After updating to a version with O8 everyone must sign in again (old cookies have no session identifier).
- An IMAP session of an account disabled in the meantime stays connected but sees an empty view; POP3 disconnects.
- An open SignalR connection of a demoted administrator keeps receiving session/log events until it reconnects.
- There is no access recovery when all administrators are lost through the panel alone: bootstrap closes for good. Safeguards:
  the last active administrator cannot be deleted or disabled; keep a second administrator as a spare. A local recovery
  command exists: `--reset-admin-password --admin-user <login>` (ADR-039).
- Local accounts can use passkeys (ADR-076, ADR-078) and Entra ID accounts sign in at Microsoft (ADR-073); there are no one-time codes (TOTP, SMS). The second
  factor protects the panel; API tokens work without it.

## Audit

- Append-only protects against application code, not against a person with access to the database file (no hash chain).
- Message reads go to a separate read log (ADR-088), as metadata only and throttled to one entry per account and message per 10 minutes, so it shows that a message was read, not how many times in that window. The window is in memory and resets on restart. The read log is not protected by database triggers against UPDATE/DELETE (the audit log is).

## Deployment and platforms

- PowerShell 7+ only.
- One TLS certificate for all listeners; there is no choice of a certificate from the Store in the panel (stage 13 skipped).
- The firewall does not follow listeners automatically (`update-firewall-rules.ps1` after a change).
- The Desktop app (Windows, WebView), the TUI (`--tui`, full local access) and Docker images were not tested
  in multi-user mode. The TUI has no role control (local operator).
- The MSI installer and the zip package are self-contained, so they are larger (about 70 MB) and .NET security fixes arrive only with a new release.

## Tests

- `New.LumiSoft.Net.Tests` (`netcoreapp3.1`) and `Huherko.FakeSmtp.Desktop.Tests` (Windows) are not run.
- 6 `Rnwood.SmtpServer.Tests` tests need IPv6 and a second network interface; in a container without IPv6 they are red
  (the upstream baseline, not a regression).
- `npm run lint` has 3 errors in upstream configuration files (baseline).

## Dependencies

- **[open]** The build reports known vulnerabilities in upstream dependencies, checked at stage 15 (AngleSharp, MailKit,
  System.Security.Cryptography.Pkcs); since then AngleSharp and MailKit/MimeKit were updated (ADR-037). Re-check with
  `dotnet list package --vulnerable`.
