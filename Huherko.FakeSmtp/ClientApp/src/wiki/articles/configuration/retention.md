---
title: Retention
summary: Delete old messages, logs and exports automatically by age, number or size.
order: 70
admin: true
keywords: retention, cleanup, delete old, storage limit, disk space, retencja, czyszczenie, limit miejsca, kasowanie starych
related: delete-messages, audit-log, diagnostics-screen, server-settings
features: OBS.retention, CONFIG.retention, CONFIG.messages_to_keep, IDEM.retention, TASKS.retention_and_backup
where: Settings, Retention and General
access: Administrator
requires: nothing
status: verified
---
By default the program keeps every message forever. On a busy server set at least one limit.

## Step by step

1. Open Settings, **Retention**.
2. Set the number of days or the storage limit, and what happens when the limit is exceeded.
3. Press **Save**.
4. Open Monitoring, **Diagnostics**. **Run retention now** starts the deletion at once and shows the result.

## Options and defaults

| Field | Default | Meaning |
| --- | --- | --- |
| Delete messages older than | 0 = keep forever | in days, up to 3650 |
| Message storage limit | 0 = no limit | in MB, size of all messages |
| When the storage limit is exceeded | warn only | or delete the oldest messages |
| Keep audit log for | 365 | in days, 30 to 3650, 0 = forever; also for the read log |
| # of Messages to Keep per mailbox (General) | 0 = no limit | works at once when a message arrives |

The check runs one minute after the start and then every 60 minutes (`ServerOptions:RetentionCheckIntervalMinutes`). The names of all settings are in [Server settings](wiki:server-settings#retention-and-export).

## Example

A test server keeps 14 days and at most 5 GB:

```json
{
  "ServerOptions": {
    "MessageRetentionDays": 14,
    "MessageRetentionMaxStorageMb": 5120,
    "MessageRetentionOverflowAction": "DeleteOldest"
  }
}
```

## Problems and fixes

| Problem | Fix |
| --- | --- |
| The database file stays large | SQLite uses the free space again for new messages; the file does not become smaller by itself |
| Diagnostics warns about the storage limit | choose "delete the oldest" or raise the limit |
| Messages disappear too early | the number for each mailbox is set; look at `message.retention_purged` in the [audit log](wiki:audit-log) |

## Limitations

The limits apply to all users and mailboxes in the same way. A message is deleted even if a person moved it to a folder.

## Security

Deleting is final. Every run that deletes something is recorded with the number of messages.
