---
title: Relay: send mail out of the server
summary: The switch that allows outgoing mail, and how it works together with the relay rules.
order: 50
admin: true
keywords: relay, forward, outgoing, external delivery, przekazywanie, wysyłanie na zewnątrz
related: relay-rules, relay-messages, compose-and-reply, security-checklist
features: RELAY.default_deny, RELAY.upstream_down, RELAY.background_delivery
where: Settings, Message Relay
access: Administrator
requires: a relay rule for every message that should leave
status: verified
---
By default no message leaves the server. Mail goes out only if **both** are true:

1. Relay is switched on here.
2. The message matches a [relay rule](wiki:relay-rules).

This applies to the automatic forwarding of received mail, to **Relay...**, **Reply** and **Compose** and to the same functions of the API.

## Step by step

1. Create the [relay rules](wiki:relay-rules) first and test them with **Test rules**.
2. Open Settings, **Message Relay**.
3. Switch on **Allow external relay and delivery** and press **Save**. Confirm the question.
4. The header shows **External relay: ON** in red.
5. Send a test message and check the relay sign in the message list.

## Options and defaults

| Setting | Default | Meaning |
| --- | --- | --- |
| `RelayOptions:Enabled` (`--relayenabled`) | off | allows outgoing mail |
| Server, port, TLS, login, password, sender | none | part of each [rule](wiki:relay-rules), not of this switch |

The former settings for one global relay server are [deprecated](wiki:other-settings#relay).

## Example

Test mail to `qa@team.example` should reach a real mailbox, everything else should stay. Create one Forward rule with `RECIPIENT_EMAIL = qa@team.example` and the server `smtp.team.example`, then switch relay on.

## What happens to a message

1. The message is stored and the sender gets `250`. A slow target server never delays the sender.
2. The rules are checked for each recipient.
3. Delivery runs in the background. The timeout towards the target server is 20 seconds.
4. The result is added to the message: the relay sign in the list, or a red banner with the error.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| Buttons Relay, Reply and Compose are grey | relay is off |
| `409` "External relay and delivery are disabled" | switch relay on |
| `409` "Blocked by relay rules" | no rule allows this recipient; use **Test rules** |
| "Message relay error" on the message | the target server refused it or cannot be reached; the text and the [server log](wiki:server-log) say why |

## Limitations

- There is one attempt. A failed delivery is not repeated by itself; use **Relay...** on the message.
- The server does not sign mail and does not deliver directly to the servers of the recipients; the rule names one target server.

## Security

Switching relay on or off is recorded as `settings.relay.enabled_changed`. [Diagnostics](wiki:diagnostics-screen) shows a warning while relay is on. Switch it off when you do not need it.
