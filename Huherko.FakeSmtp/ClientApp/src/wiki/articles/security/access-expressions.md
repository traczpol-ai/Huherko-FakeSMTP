---
title: Access expressions
summary: Combine access rules with AND, OR and brackets, and test them.
order: 50
admin: true
keywords: expression, and, or, brackets, wyrażenia dostępu, nawiasy, warunki
related: access-rules, object-groups, user-groups
features: ACL.expr, UI.access_rules_editor, PROP.acl_expression
where: Access rules, Expression editor
access: Administrator
requires: nothing
status: verified
---
## Step by step

1. Open the access rules of a user and press **Expression editor**, or press **Access rules** of a group.
2. Type the expression.
3. Add sample messages: sender, recipients, address of the client, port.
4. Press **Validate and test**. For every sample the window shows whether the user would see it. An error shows its position.
5. Press **Apply expression**. It replaces all rules of this user or group.

## Options and defaults

| Element | Meaning |
| --- | --- |
| `TYPE = value` | types as in [Access rules](wiki:access-rules#options-and-defaults) |
| `"value"` | quotes for values with special characters; necessary for e-mail addresses with unusual characters |
| `$name` | an [object group](wiki:object-groups) |
| `AND`, `OR` | AND binds stronger than OR |
| `( )` | brackets |

| Limit | Value |
| --- | --- |
| Length | 4000 characters |
| Rules | 200 |
| Levels of groups | 4 |
| Samples in a test | 100 |

## Example

```
(RECIPIENT_EMAIL = "alice@example.com" OR SENDER_DOMAIN = example.com)
  AND SOURCE_IP_SUBNET = 10.0.0.0/8
```

Alice sees messages for her address or from the domain example.com, but only if a computer of the internal network sent them.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| An unknown type | the message lists the allowed ones; they are not the same as in [relay rules](wiki:relay-rules) |
| "Object group ... does not exist." | create it or correct the name |
| "Object group ... holds ... entries and cannot be used with ..." | choose a group of the right kind |

## Limitations

`NOT`, wildcards and regular expressions are not available.

## Security

A test changes nothing. A missing or empty object group matches nothing, so an error never gives more access.
