---
title: Uninstall
summary: Remove the program; what happens to the data and how to keep it.
order: 80
keywords: uninstall, remove, delete, KEEP_DATA, odinstalowanie, usuwanie, dane
related: backup-and-restore, update, msi-reference
---
> [!WARNING]
> Uninstalling on Windows **deletes the data by default**: messages, accounts, settings, branding and the imported certificate. This cannot be undone. Keep the data with `KEEP_DATA=1` or `-KeepData`, or make a [backup](wiki:backup-and-restore) first.

## MSI

| Way | Data deleted | Data kept |
| --- | --- | --- |
| Settings of Windows, wizard | leave the box for deleting the data ticked | untick it |
| Command line | `msiexec /x HuherkoFakeSMTP-1.0.29-x64.msi /qn /norestart` | the same with `KEEP_DATA=1` |

An upgrade to a newer version never deletes data. The former property `REMOVE_DATA` has no effect any more.

## Zip package

```powershell
& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\uninstall-service.ps1"            # asks, then removes everything
& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\uninstall-service.ps1" -KeepData  # keeps the data and the certificate
```

## What is removed

The service, the firewall group, the program directory and, unless you keep it, the data directory and the certificate that the installer imported.

## Docker and source

Remove the container and the image, or delete the published folder. The data is removed only when you delete the volume (`docker volume rm fakesmtp-data`) or the [data directory](wiki:data-directory).

## Problems and fixes

| Problem | Fix |
| --- | --- |
| `FAKESMTP-25030` in the log | something was left behind: check the service and the firewall group `HuherkoFakeSMTP` |
| The data directory is still there | it was kept, or a program holds a file open; delete it by hand |
