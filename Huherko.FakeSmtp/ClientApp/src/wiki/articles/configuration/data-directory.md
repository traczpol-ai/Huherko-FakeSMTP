---
title: Data directory
summary: Where the program stores its data, what each file is and who may read it.
order: 50
admin: true
keywords: data directory, database, files, programdata, volume, katalog danych, baza danych, pliki
related: backup-and-restore, configuration-sources, log-files, uninstall
features: PERSIST.restart, RECOVERY.restart, RECOVERY.kill9, RECOVERY.database_locked, IDEM.restart, CONFIG.in_memory_database
---
## Location

| Installation | Directory |
| --- | --- |
| MSI and `install-service.ps1` | `C:\ProgramData\HuherkoFakeSMTP` |
| Windows, started by hand | `%APPDATA%\HuherkoFakeSMTP` |
| Linux, started by hand | `~/.config/HuherkoFakeSMTP` (`XDG_CONFIG_HOME`) |
| Docker | the volume of the container, see [Docker](wiki:install-docker) |
| Any | the directory of `--baseappdatapath=` |

[Diagnostics](wiki:diagnostics-screen) shows the directory in use.

## Content

| File or folder | Content |
| --- | --- |
| `database.db`, `database.db-wal`, `database.db-shm` | messages, accounts, rules, listeners, audit log and read log (SQLite) |
| `appsettings.json` | settings that the panel saves |
| `bootstrap-token.txt` | one-time token until the first administrator exists |
| `initial-admin-password.txt` | [one-time password](wiki:first-start#one-time-password) of the first administrator until it is changed |
| `tls` | certificate that was uploaded in the panel, with private key |
| `selfsigned-certificate.pfx`, `selfsigned-certificate.cer` | certificate that the program created |
| `session-keys` | Linux and macOS: keys of the session cookies, encrypted with a certificate that is stored elsewhere, see [Session keys](wiki:other-settings#session-keys-on-linux) |
| `branding` | own name and logo |
| `exports` | finished exports, deleted after 24 hours |
| `logs` | [log files](wiki:log-files), if switched on |
| `csp-reports.log` | blocked content of the panel, see [Panel protection](wiki:panel-protection) |

## Access

The directory contains messages and private keys. Only the service account and the administrators of the computer need access; the installer and the script for the service set this. The logins and passwords of relay servers are in the database in readable form, because the program needs them to sign in.

## Move the directory

1. Stop the program.
2. Copy the whole directory.
3. Start it with `--baseappdatapath=` and the new path. With the MSI set the property `DATADIR`, see [MSI properties](wiki:msi-reference).

> [!WARNING]
> Do not put the database on a network share. SQLite needs a local disk.
