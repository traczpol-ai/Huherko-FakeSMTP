---
title: Relay stored messages
summary: Send a captured message on to its recipients or to another address.
order: 140
admin: true
keywords: relay, forward, resend, przekaż, wyślij dalej
related: relay, relay-rules, compose-and-reply
features: RELAY.rules_engine
where: button Relay... in the list or the message
access: Administrator
requires: relay switched on and a matching rule
status: verified
---
## Step by step

1. Open a message or tick several and press **Relay...**.
2. Type the addresses, separated by commas. Leave the field empty for the original recipients.
3. Confirm. The panel shows how many messages were sent, blocked or failed.

A relayed message has an arrow in the list.

## Options and defaults

| Field | Meaning |
| --- | --- |
| Addresses | empty = recipients of the envelope |

Server, login and sender come from the [relay rule](wiki:relay-rules) that matches.

## Example

A real mailbox should get one captured message: press **Relay...** and type `me@team.example`. The rule for `RECIPIENT_DOMAIN = team.example` decides the server.

## Problems and fixes

| Result | Meaning |
| --- | --- |
| blocked | no Forward rule with the scope Manual or Both for this address |
| failed | the target server refused it or cannot be reached |
| "Message not found" | somebody deleted it meanwhile |

## Limitations

The content is sent as it was received. Only the sender can be replaced, by the rule.

## Security

A message can contain personal data. Check the recipients before you confirm. The action is recorded as `message.relayed`.
