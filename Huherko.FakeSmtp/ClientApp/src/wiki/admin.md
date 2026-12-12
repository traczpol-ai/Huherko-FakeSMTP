# Administrator guide

This guide covers the administration tabs, visible to users with the Administrator role.

## Users and groups

The Users tab creates, edits, disables and deletes accounts and resets passwords. When you create an account you choose how it signs in: **Local** (you set a temporary password) or **Microsoft Entra ID** (no password; enter the person's e-mail/UPN, or use an e-mail address as the login). The Sign-in column shows the method.

![New user with Entra ID](wiki/new-user-entra.png)

 User groups (own **User groups** tab) collect users; groups can be used in access rules and can grant export permissions. A disabled group grants nothing.

## Access rules

Which messages a user sees is decided by access rules built from conditions on sender, recipients, domains, sending server address and more. Conditions can be combined with AND, OR and parentheses, using the graphical builder or by typing the expression. Object groups (own **Object groups** tab: lists of addresses, domains or IPs) can be reused in many rules. The rule tester shows which messages a rule would match before you rely on it. Administrators see every message.

## Relay rules

Relaying forwards accepted messages to another server. Nothing leaves the server unless a relay rule matches: there are no default rules. Rules use the same expression engine as access rules, have priorities, and choose an action (forward, redirect or block) and the target server. Decisions are logged.

## Branding

The **Branding** tab gives the instance its own name and logo (PNG, JPEG or SVG up to 512 KB). The name replaces "Huherko FakeSMTP" in the header, the sign-in page, the browser tab and the About window; "Restore default branding" undoes it. The smtp4dev attribution, licence and version always stay visible. Settings live in the data directory, so updates keep them. SVG logos are cleaned of scripts and external references, and the file type is checked by content. Only administrators in a browser session can change it (not API tokens), and changes are audited.

![Branding tab](wiki/branding.png)

## Listeners and certificates

The Listeners tab configures SMTP, IMAP and POP3 listeners (ports, TLS mode). The TLS certificate tab uploads a certificate, which is also used for the web interface when HTTPS is enabled.

## Microsoft Entra ID

The Entra ID settings let users sign in with Microsoft. Set the tenant, application (client) id and redirect address; the client secret comes from the server configuration, never from the screen. Accounts are never created automatically. An account created with the Entra ID method waits for its first Microsoft sign-in, is matched by e-mail/UPN and from then on is bound to the person's immutable object id. For existing accounts you can still enter the e-mail/UPN or object id by hand. You can disable password sign-in for non-administrators; administrators always keep it.

## Export permissions

Export access is a tab with one row per user and per group. Permissions are EML, MSG, CSV, XLSX, PDF, PST and OTHER_USERS (export another user's mailbox). Permissions add up across the user and their enabled groups. Existing accounts keep EML and MSG; everything else is off until you grant it. Administrators can use every format but still need OTHER_USERS to export another mailbox. Permissions are checked again while an export runs, so removing one stops a running export.

![Export access](wiki/exportaccess.png)

Settings: `ExportRetentionHours` (default 24), `ExportMaxMessages` (100000 per export) and `ExportMaxConcurrentJobs` (2). Export files live in the `exports` folder of the data directory and are removed automatically.

## API access for automation

Systems that integrate with the server should use API tokens of a dedicated account with only the access it needs (tokens have the same scope as their owner; the API browser's external-system examples use a placeholder, never a real token). Tokens for a user are created in the Users tab (**API tokens**) or by the user. Never hand out the browser session or an administrator's token for routine automation.

## Audit log

The Audit tab lists sign-ins, changes to users, permissions, rules and certificates, imports, global deletes and exports (user, time, format, scope, count and result; never message content).

## Diagnostics

The Diagnostics tab shows server status and settings useful when something goes wrong.
