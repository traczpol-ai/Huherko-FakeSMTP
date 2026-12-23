---
title: Mail rules
summary: File, mark or remove your own mail automatically when it arrives.
order: 80
keywords: rules, automatic, filter, move, reguły poczty, automatyczne, filtrowanie, przenoszenie
related: folders, read-state, relay-rules, api-folders-rules-exports
features: MAILRULE.apply_on_delivery, UI.mail_rules
where: tab Messages, button Rules
access: everybody, for the own mail
requires: nothing
status: verified
---
Mail rules change only your own view. To send mail to other addresses an administrator uses [relay rules](wiki:relay-rules).

## Step by step

1. Press **Rules** and then **New rule**. Or right-click a message and choose **Create rule from message...**.
2. Type a name and choose **all conditions** or **any condition**.
3. Add conditions: field, operator and value.
4. Add actions.
5. Press **Test on my mail**. The window shows how many of your latest messages match. Nothing is changed.
6. Press **Save**. The rule works for new mail.
7. To use it for older mail press the play button in the list.

## Options and defaults

| Part | Values | Limit |
| --- | --- | --- |
| Field | Sender, Sender domain, Recipient, Subject, Body | 10 conditions |
| Operator | contains, equals, starts with, ends with | |
| Value | text without regard to upper and lower case | 500 characters |
| Action | Move to folder, Copy to folder, Mark as read, Mark as important, Assign category, Delete (from my mailbox only) | 10 actions |
| Stop processing more rules | the rules below are skipped | off |
| Enabled | | on |

Rules run from top to bottom; change the order with the arrows. You can have up to 100 rules. A category has up to 50 characters and no comma.

## Example

| Part | Value |
| --- | --- |
| Name | Build robots |
| Condition | Sender domain equals `build.example.com` |
| Actions | Move to folder `Projects/Alpha`, Mark as read |
| Stop processing more rules | on |

## Problems and fixes

| Problem | Fix |
| --- | --- |
| The rule does nothing | it is disabled, or an earlier rule stops the processing |
| A warning about the folder | the folder was deleted: choose another one |
| "Move to folder and delete cannot be combined in one rule." | use one of the two actions |
| Old messages did not move | run the rule with the play button |

## Limitations

The test and the run on existing mail look at your 2000 latest messages.

## Security

A rule cannot show you a message that the access rules do not allow. The condition "Recipient" does not reveal hidden recipients.
