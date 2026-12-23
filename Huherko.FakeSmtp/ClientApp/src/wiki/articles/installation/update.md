---
title: Update
summary: Update the MSI, zip, Docker or source installation; what stays and how to go back.
order: 70
keywords: upgrade, update, migration, rollback, new version, aktualizacja, migracja
related: backup-and-restore, changelog, install-windows-msi, uninstall
features: ACL.migrations, TEST.migration, TEST.rollback
---
Messages, accounts, rules and settings stay. The database is upgraded automatically at the first start of the new version.

## Before the update

1. Read the [change history](wiki:changelog), above all "Breaking changes" and "Upgrade notes".
2. Make a [backup](wiki:backup-and-restore). It is the only way back, because an older version refuses a database of a newer one.

## Steps

| Installation | What to do |
| --- | --- |
| MSI | run the newer MSI, or `msiexec /i ... /qn`; the properties you leave out keep their values |
| Zip | run `install-service.ps1` from the new package with the same parameters |
| Zip to MSI | install the MSI into the same directory; it takes over the service and the data |
| Docker | build the new image, remove the container and start a new one with the same volume |
| Source | `git pull`, publish again and restart |

After the update open **About** in the user menu and check the version. Reload open browser tabs once.

## Go back to the earlier version

1. Uninstall the new version and **keep or restore the data**: read [Uninstall](wiki:uninstall) first, because it deletes the data by default.
2. Put the backup back.
3. Install the earlier version.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| The program stops and says that the database is from a newer version | install the newer version again or restore the backup; the database was not changed |
| msiexec ends with 1638 | the installed version is newer than the MSI |
| A page of the panel does not load after the update | reload the browser tab |
