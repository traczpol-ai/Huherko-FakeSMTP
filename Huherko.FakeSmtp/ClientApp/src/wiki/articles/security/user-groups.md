---
title: User groups
summary: Give permissions, access rules and export rights to several users at once.
order: 30
admin: true
keywords: group, team, members, grupy, zespół, członkowie
related: users, access-rules, object-groups, export-permissions
features: ADMIN.user_groups, UI.user_groups_form, IDEM.group_members
where: Access, User groups
access: Administrator
requires: accounts
status: verified
---
## Step by step

1. Open **Access**, **User groups** and press **New group**.
2. Type a name, select the members and tick the permissions.
3. Press **Save**.
4. Press **Access rules** in the row and write an [expression](wiki:access-expressions) for the whole group.

## Options and defaults

| Field | Meaning |
| --- | --- |
| Name, Description | the name is unique |
| Members | accounts; a person can be in several groups |
| Permissions granted to members | the same three as for [users](wiki:users#permissions) |
| Enabled | a disabled group grants nothing |

Rights are added: a user has a right if the account **or** one of the active groups has it. A group cannot take a right away.

## Example

The group "Frontend" has the access expression `RECIPIENT_EMAIL = $frontend-boxes`, the permission "Can mark messages as read" and the export format PDF. A new colleague gets everything by joining the group.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| A member does not have a right | the group is disabled, or the right was given to another group |
| A user keeps access after leaving | an own rule or another group still allows it |

## Limitations

- A group cannot contain another group.
- Groups of Entra ID are not used.

## Security

Changes work with the next request and are recorded as `user_group.created`, `user_group.updated`, `user_group.members_replaced` and `user_group.deleted`.
