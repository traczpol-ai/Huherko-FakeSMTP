---
title: Export permissions
summary: Who may export messages, in which format, and from other mailboxes.
order: 130
admin: true
keywords: export, permissions, EXPORT_PST, EXPORT_PDF, uprawnienia eksportu, eksport
related: export-messages, export-formats, user-groups
features: ADMIN.export_access, UI.export_access_form, EXPORT.user_cannot_export_others
where: Settings, Export access
access: Administrator
requires: nothing
status: verified
---
![Export access](wiki/exportaccess.png)

## Step by step

1. Open Settings, **Export access**. There is one row for every user and every group.
2. Tick the formats.
3. Save. The person sees the formats in the [export](wiki:export-messages) at once.

## Options and defaults

| Permission | Default for users |
| --- | --- |
| `EXPORT_EML`, `EXPORT_MSG` | on |
| `EXPORT_CSV`, `EXPORT_XLSX`, `EXPORT_PDF`, `EXPORT_PST` | off |
| `EXPORT_OTHER_USERS`: choose the mailbox of another person | off, also for administrators |

Rights of the account and of its active groups are added. Administrators may use all formats.

## Example

The group "Audit" gets CSV and PDF. Its members can export the messages that their [access rules](wiki:access-rules) allow, but not more.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| A user can still export a format | a group gives the permission |
| A running export stopped | the permission was removed while it ran |

## Limitations

**Download** of an open message as EML or MSG does not need these permissions.

## Security

An export contains whole messages. `EXPORT_OTHER_USERS` lets a person read foreign mail, so give it only for a special reason. Changes are recorded as `export.permissions_changed`.
