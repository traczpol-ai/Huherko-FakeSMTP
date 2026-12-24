---
title: Backup and restore
summary: Save the data directory, restore it and move to another computer.
order: 60
admin: true
keywords: backup, restore, move, disaster recovery, kopia zapasowa, przywracanie, przenoszenie
related: data-directory, update, uninstall
features: TEST.backup_restore, TEST.rollback, RECOVERY.database_replaced, RECOVERY.corrupt_database
where: data directory on the server
access: administrator of the computer
requires: free disk space of the size of the data directory
status: verified
---
The program has no backup button. A backup is a copy of the [data directory](wiki:data-directory).

## Step by step

### Backup on Windows

```powershell
Stop-Service HuherkoFakeSMTP
Copy-Item C:\ProgramData\HuherkoFakeSMTP D:\Backup\fakesmtp -Recurse
Start-Service HuherkoFakeSMTP
```

### Backup on Linux without a stop

SQLite can copy a database in use:

```bash
sqlite3 /var/lib/fakesmtp/database.db ".backup '/backup/database.db'"
cp -a /var/lib/fakesmtp/appsettings.json /var/lib/fakesmtp/tls /var/lib/fakesmtp/branding /backup/
```

### Restore

1. Stop the program.
2. Move the present data directory away.
3. Copy the backup to its place. If the backup contains only `database.db`, there must be no old `database.db-wal` next to it.
4. On Windows check the rights: the service account needs to write.
5. Start the program and open [Diagnostics](wiki:diagnostics-screen), **Check database**.

## Options and defaults

| Part | Necessary |
| --- | --- |
| `database.db` with `-wal` and `-shm` | yes |
| `appsettings.json` | yes, for the settings of the panel |
| `tls`, `selfsigned-certificate.*`, `branding` | yes, if you use them |
| `session-keys` | no; without them, or without their certificate, everybody signs in again |
| `logs`, `csp-reports.log` | as you like |
| `exports` | no |

Secrets in environment variables and service arguments are not in the directory. Write them down separately.

## Example

To move to another computer: install the same version there, stop it, restore the backup and start it. Certificates of the Windows store have to be moved separately.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| The program says that the database is from a newer version | install this newer version |
| "The database file ... is damaged or is not a database" and the program does not start | the copy was made while the program was writing: use another backup and stop the service next time |
| "The settings could not be saved" after a restore | wrong rights on the files |

## Limitations

There are no scheduled and no partial backups. An [export](wiki:export-messages) saves messages but no accounts and rules.

## Security

A backup contains all messages, hashes of passwords and private keys. Encrypt it and limit the access. On Linux the [certificate of the session keys](wiki:other-settings#session-keys-on-linux) is not in the data directory; if you save it, keep it apart from the backup.
