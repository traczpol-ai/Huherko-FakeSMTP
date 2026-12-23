---
title: Settings dialog
summary: Every tab of the Settings, what is set there and which article explains it.
order: 30
admin: true
keywords: settings, options, gear, configuration, ustawienia, opcje, konfiguracja
related: configuration-sources, server-settings, listeners, relay-rules
features: UI.settings_dialog, ADMIN.server_settings_input, IDEM.settings_put
where: gear button in the header
access: Administrator
requires: a writable data directory
status: verified
---
All settings of the server are in one dialog. The groups are on the left; on a narrow screen they are in a list at the top.

![Settings dialog](wiki/settings-sidebar.png)

## Tabs

| Group | Tab | Content | Article |
| --- | --- | --- | --- |
| General | General | name, network access, limits, HTML checks | [Server settings](wiki:server-settings#general) |
| General | User Settings | page size and theme of **your** browser | [Appearance](wiki:appearance) |
| General | Desktop | only in the Windows desktop app | [Desktop app](wiki:desktop-app) |
| General | Branding | name and logo | [Branding](wiki:branding) |
| General | Retention | deletion of old messages and log entries | [Retention](wiki:retention) |
| General | Log files | logs for Wazuh and other systems | [Log files](wiki:log-files) |
| Mail servers | SMTP Server | port, TLS, sign-in, expressions | [SMTP server](wiki:smtp-server) |
| Mail servers | IMAP Server | port and TLS | [IMAP server](wiki:imap-server) |
| Mail servers | POP3 Server | port and TLS | [POP3 server](wiki:pop3-server) |
| Mail servers | Listeners | more ports and addresses | [Listeners](wiki:listeners) |
| Mail servers | TLS certificate | certificate and HTTPS for the panel | [TLS certificate](wiki:tls-certificate) |
| Routing and relay | Mailboxes | where messages are kept | [Mailbox routing](wiki:mailbox-routing) |
| Routing and relay | Message Relay | switch for outgoing mail | [Relay](wiki:relay) |
| Routing and relay | Relay rules | what may leave and through which server | [Relay rules](wiki:relay-rules) |
| Security and identity | Passkeys | passkey for all local users | [Require passkeys](wiki:passkey-policy) |
| Security and identity | Entra ID | Microsoft sign-in | [Microsoft Entra ID](wiki:entra-id) |
| Security and identity | API tokens | length, lifetime and list of all tokens | [Manage API tokens](wiki:token-administration) |
| Security and identity | Export access | who may export in which format | [Export permissions](wiki:export-permissions) |

## Step by step

1. Click the gear in the header and choose a tab.
2. Change the values.
3. Press **Save** at the bottom. The tabs Listeners, TLS certificate, Entra ID, Branding, Export access, Passkeys, API tokens and Relay rules have their own buttons and save separately.
4. The new values work at once. The mail servers restart if their settings changed.

## Options and defaults

A field with the hint "Locked" gets its value from an environment variable or the command line and cannot be changed here. Every field, its default and its name in the settings file are in [Server settings](wiki:server-settings).

## Example

To limit messages to 10 MB: **General**, "Max message size in MB", `10`, **Save**. The SMTP server then announces `SIZE 10485760` and refuses larger messages with `552`.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| All fields are grey | the settings are locked with `LockSettings` or `--nousersettings`, or the data directory is read-only |
| One field is grey | it is set by an environment variable or an argument: change it there |
| Saving fails with "The settings could not be saved" | the service account cannot write in the [data directory](wiki:data-directory) |
| The dialog shows an old value | reload the page: another administrator may have changed it |

## Limitations

- Ports of the web panel, the database and several security options are not in the dialog; set them in the [settings file](wiki:configuration-sources).
- A restart of the SMTP server cuts connections that are open at that moment.

## Security

Every save is in the [audit log](wiki:audit-log) as `settings.updated`, with old and new values. Secrets appear only as "changed".
