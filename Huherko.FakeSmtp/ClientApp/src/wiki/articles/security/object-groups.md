---
title: Object groups
summary: Named lists of e-mail addresses, domains or IP addresses for rules.
order: 60
admin: true
keywords: object group, list, addresses, domains, cidr, grupy obiektów, listy adresów
related: access-rules, access-expressions, relay-rules
features: ADMIN.object_groups, UI.object_groups_form
where: Access, Object groups
access: Administrator
requires: nothing
status: verified
---
Write a list once and use it in many rules. A change of the list works in all of them.

## Step by step

1. Open **Access**, **Object groups** and create a group.
2. Type a name without spaces, for example `staff`, and choose the kind.
3. Type one entry on each line and press **Save**.
4. Use it in a rule: `RECIPIENT_EMAIL = $staff`.

## Options and defaults

| Kind | Entries | Use in access rules | Use in relay rules |
| --- | --- | --- | --- |
| E-mail | addresses | `RECIPIENT_EMAIL`, `ENVELOPE_SENDER`, `HEADER_FROM` | `SENDER_EMAIL`, `RECIPIENT_EMAIL` |
| Domain | domains | `SENDER_DOMAIN` | `SENDER_DOMAIN`, `RECIPIENT_DOMAIN` |
| IP | addresses and networks | `SOURCE_IP`, `SOURCE_IP_SUBNET` | `SOURCE_IP`, `RELAY_IP` |

| Limit | Value |
| --- | --- |
| Groups | 500 |
| Entries of a group | 5000 |
| Name | 100 characters |
| Description | 500 characters |

## Example

The group `office` of the kind IP with `10.0.0.0/8` and `192.0.2.10`, and the rule `SOURCE_IP = $office`.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| "The group is used by ... access rule(s)" | remove it from the rules before you rename or delete it |
| An entry is refused | the message shows the line, for example a duplicate or a wrong address |

## Limitations

The kind cannot be changed later. A group cannot contain another group.

## Security

Changes are recorded as `acl_object.created`, `acl_object.updated` and `acl_object.deleted`.
