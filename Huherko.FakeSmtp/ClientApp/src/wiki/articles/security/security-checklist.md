---
title: Security checklist
summary: What to check before other people use the server.
order: 140
admin: true
keywords: checklist, hardening, production, lista kontrolna, zabezpieczenie, utwardzanie
related: security-model, panel-https, mail-tls, backup-and-restore
---
## Network

- [HTTPS for the panel](wiki:panel-https) is on, or the panel is open only on this computer.
- The firewall allows the mail ports only for the networks that need them.
- The server is **not** reachable from the internet.

## Accounts

- There are two administrators with long passwords.
- Each person has an own account, and leavers are disabled.
- Local users need a [passkey](wiki:passkey-policy) or sign in with [Entra ID](wiki:entra-id).
- Each script has its own account with the role User and an own [token](wiki:api-tokens).

## Mail

- IMAP and POP3 are off if nobody uses them; otherwise their [encryption](wiki:mail-tls) stays on.
- [Relay](wiki:relay) is off, or its rules name exact recipients.
- "Allow Any Credentials" is off if only known applications may send.

## Data

- [Retention](wiki:retention) is set, so that test data do not stay forever.
- A [backup](wiki:backup-and-restore) exists, is protected, and you have tried a restore.
- Only the service account can read the [data directory](wiki:data-directory).

## Control

- [Diagnostics](wiki:diagnostics-screen) shows no warning.
- Somebody looks at the [audit log](wiki:audit-log), or it goes to a [log system](wiki:log-files).
- The program is [updated](wiki:update) regularly.

## Settings that must stay off

| Setting | Why |
| --- | --- |
| `DisableMessageSanitisation` | a received message could attack an administrator |
| `ImapAllowAnonymous`, `Pop3AllowAnonymous` | everybody could read the default mailbox |
| `RecreateDb` | all data are deleted at the next start |
| `ContentSecurityPolicyMode` = `Off` | removes a protection of the panel |
