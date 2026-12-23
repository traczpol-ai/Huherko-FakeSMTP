---
title: Where settings come from
summary: Settings files, environment variables, command line, and which one wins.
order: 10
admin: true
keywords: appsettings.json, environment variables, priority, override, locked, zmienne środowiskowe, plik konfiguracyjny, pierwszeństwo
related: server-settings, other-settings, command-line, data-directory, settings-dialog
features: CONFIG.option_catalog, CONFIG.settings_persist, CONFIG.first_run, SEC.config_and_error_injection
---
## Order

A later source replaces an earlier one.

| Order | Source | Use it for |
| --- | --- | --- |
| 1 | `appsettings.json` next to the program | defaults; an update replaces this file, so do not edit it |
| 2 | `appsettings.json` in the [data directory](wiki:data-directory) | your settings; the panel saves here |
| 3 | environment variables | Docker, secrets |
| 4 | [command line](wiki:command-line) | tests, fixed values |

A setting from 3 or 4 is locked in the [Settings dialog](wiki:settings-dialog).

Accounts, access rules, relay rules, additional listeners, Entra tenants, templates and logs are not in these files. They are in the database.

## Settings file

```json
{
  "ServerOptions": {
    "Port": 2525,
    "HostName": "mail-test.example",
    "MaxMessageSize": 10485760
  },
  "RelayOptions": {
    "Enabled": false
  }
}
```

Write only the values that you change. The program reads the file again when it changes. The web addresses (`Urls`), `BasePath`, `Database` and the POP3 port need a restart.

## Environment variables

Two underscores separate the levels. A list has a number for each entry.

```bash
ServerOptions__Port=2525
ServerOptions__Mailboxes__0__Name=Sales
ServerOptions__Mailboxes__0__Recipients=*@sales.example.com
RelayOptions__Enabled=false
Entra__Tenants__0__ClientSecret=REPLACE_WITH_THE_SECRET
```

## Lock the settings

| Option | Effect |
| --- | --- |
| `ServerOptions:LockSettings`, `--locksettings` | the panel shows the settings but does not save them |
| `--nousersettings` | the file in the data directory is ignored and the panel cannot save |

## Check the result

Start with `--debugsettings` to print the values. Or open [Diagnostics](wiki:diagnostics-screen) and the Settings dialog.

> [!WARNING]
> `--debugsettings` is meant for a short check. Do not publish its output.
