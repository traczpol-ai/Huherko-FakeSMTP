# Relay and sending to the outside

By default Huherko FakeSMTP sends nothing out of itself. A message can leave only when
**both** conditions are met:

1. an administrator turned relay on (**`RelayOptions.Enabled`**, `false` by default),
2. the message matches a **relay rule** defined by an administrator in the **Relay rules** tab.

**There are no default rules.** If the administrator defines no rules, no message leaves, even
with relay turned on and an SMTP server configured. This applies to every way of sending:

- automatic forwarding of messages received over SMTP,
- manual relay of a message (`POST api/messages/{id}/relay`),
- reply and new message (Reply/Compose, `send`).

The old upstream settings **Auto-Relay Recipients** (`AutomaticEmails`, `--relayautomaticallyemails`) and **Auto relay
expression** (`AutomaticRelayExpression`) are **ignored**. If they are set, the server logs a warning at
startup and Settings > Relay rules shows a notice. The behaviour they gave has to be recreated with rules.

## Relay rules

The **Relay rules** tab (`#/relay-rules`), for the Administrator role only. A rule has:

| Field | Meaning |
|------|-----------|
| Name | description for the administrator |
| Enabled | a disabled rule is saved but has no effect |
| Action | **Forward**: send to the recipient; **Redirect**: send to the given addresses instead of the recipient; **Block**: do not send (an exception to rules further down) |
| Scope | **Automatic**: messages received over SMTP; **Manual**: the administrator's Relay, Reply and Compose; **Both**: both |
| Target server | **required** for Forward and Redirect: IP address or DNS name of an SMTP server, port (default 25) and TLS mode (default Auto) |
| Login, Password | optional login and password for that server (empty = no authentication); the password is never shown again, an empty field keeps it, unless the server of the rule changes: then type it again |
| Sender address | optional; replaces the envelope sender and the `From` header of messages sent by this rule (empty = original sender) |
| Conditions | at least one (list below) |

### Conditions

| Type (API) | In the panel | What it is compared with |
|-----------|----------|-------------------------|
| `SENDER_EMAIL` | Sender address | the envelope sender (MAIL FROM) **or** the From header |
| `SENDER_DOMAIN` | Sender domain | the sender domain from the envelope **or** from the From header |
| `RECIPIENT_EMAIL` | Recipient address | the recipient the decision is being made for |
| `RECIPIENT_DOMAIN` | Recipient domain | the domain of that recipient |
| `SOURCE_IP` | Sending server IP | the IP address of the server that connected to Huherko FakeSMTP |
| `SOURCE_HOST` | Sending server name (EHLO) | the name that server gave in HELO/EHLO |
| `RELAY_HOST` | Intermediate server name (Received) | any server name from the `Received` headers (`from ...`, the name in parentheses, `by ...`) |
| `RELAY_IP` | Intermediate server IP (Received) | any IP address from the `Received` headers |

Values:

- addresses and domains are normalized the same way as in access rules (lower case, Unicode instead of Punycode),
- domains and server names: exact (`example.com`) or subdomains (`*.example.com`: matches `mx.example.com`,
  does not match `example.com`),
- IP addresses: a single address (`192.0.2.10`, `2001:db8::1`) or a CIDR subnet (`10.0.0.0/8`).

### How the decision is made

1. For each recipient separately (on receipt: the envelope recipients delivered to this copy of the message; for manual
   sending: every given address) the rules are checked **from top to bottom**.
2. A rule matches when **all types** of its conditions match; several conditions **of the same type** are an alternative
   (for example two sender domains).
3. The **first** enabled, matching rule with the right scope decides (Forward, Redirect or Block).
4. **No matching rule = the message does not leave.**

Manual sending (Relay to given addresses, Reply, Compose) is allowed only when **every** address hits a
**Forward** rule with scope Manual or Both; otherwise the whole send is rejected (`409` "Blocked by
relay rules" with a list of addresses). Relaying a message without given addresses works as on receipt, but with Manual rules.

A new message and a reply from the panel have no sending server and no `Received` headers, so `SOURCE_*` and
`RELAY_*` conditions never match them.

### Target server

A Forward or Redirect rule can name its own SMTP server: an IP address (`192.0.2.25`, `2001:db8::25`) or a DNS
name (`smtp.partner.example`), a port from 1 to 65535 and a TLS mode (`None`, `Auto`, `SslOnConnect`, `StartTls`,
`StartTlsWhenAvailable`). The name is stored in ASCII (Punycode). The login and password belong to the rule and are used only
for that rule's server (no login = unauthenticated connection). The password is stored in the database like the former global
relay password was stored in the settings file, is never returned by the API and never written to the audit log. An optional
sender address replaces the envelope sender and `From` header of every message that this rule sends, relayed automatically or
sent with Relay, Reply, Compose or the API.

**The relay server is set only in the rules** (ADR-090). Save refuses a Forward or Redirect rule without a server (`400`,
field `rules[n].targetHost`), and a server that is a listener of this instance, because the message would come back to it. A
listener added later is recognised before sending. Older rules saved without a server, and the former global server of Settings → Message Relay
(`RelayOptions:SmtpServer`, `SmtpPort`, `TlsMode`, `Login`, `Password`, `SenderAddress`), are handled once at the first start
of this version: every rule without a server gets that server and its login and password, and the former sender address is
copied into the rules that have none. After that the global values are not used any more (they may stay in the settings
file without effect).

**Delivery runs in the background.** A received message is stored and acknowledged (SMTP `250`) first; the relay happens
afterwards, so a slow or unreachable target server never delays the sender or blocks later mail. The connection and read
timeout towards the target is 20 seconds. The outcome is added to the message afterwards: the relay records on success, or
the relay error shown on the message and in the server log. A rule whose target is this server's own SMTP listener
(host resolving to this machine and the port of one of its SMTP listeners) is rejected with an error, because relaying to
itself would loop.

### Rule test

Below the rule list there is a **Test rules** panel: you give the sender, recipients, IP and name of the sending server, the `Received`
headers and the mode, and the panel shows for each recipient the matching rule, the result and the server, for the rules visible on
the screen, unsaved ones too. Nothing is sent. API: `POST api/admin/relay-rules/test` (also with the `messageId`
of a message from the database).

## Condition expressions (ADR-057)

Instead of a list of conditions a rule can use an expression with `AND`, `OR` and parentheses, for example:

```
SENDER_DOMAIN = corp.example AND (SOURCE_IP = 10.0.0.0/8 OR RECIPIENT_DOMAIN IN partners)
```

- Fields are the condition types above. `FIELD IN name` (or `FIELD = $name`) refers to an object group from Access rules > Object groups: email groups for `SENDER_EMAIL`/`RECIPIENT_EMAIL`, domain groups for `SENDER_DOMAIN`/`RECIPIENT_DOMAIN`, IP groups for `SOURCE_IP`/`RELAY_IP`.
- `NOT` is not supported. Rules written with the older condition list are shown as the equivalent expression and keep their behavior.
- Saving fails if a group does not exist or has the wrong kind. Changing a group applies to the next message.
- A rule that can never apply because an earlier enabled rule has the same conditions and scope is marked with a warning.
- Rules with their own target server send without authentication; SMTP credentials exist only for the server in Settings.

## API

Only from an administrator's browser session (like access rules; an API token is not enough):

- `GET api/admin/relay-rules`: rules, version, relay state, the server from the settings,
- `PUT api/admin/relay-rules`: replaces the whole list: `{ "expectedVersion": "...", "rules": [ { "name", "isEnabled",
  "action", "scope", "redirectTo": [], "targetHost", "targetPort", "targetTlsMode", "conditions": [ { "type", "value" } ] } ] }`;
  list order = checking order; an empty list removes all rules; `400` errors name the field
  (for example `rules[0].conditions[1].value`); a stale version = `409`,
- `POST api/admin/relay-rules/test`, `GET api/admin/relay-rules/types`.

Every save is in the audit log (`settings.relay.rules_replaced`, with the list of added and removed rules).

## Enforcement

1. Without consent (`Enabled = false`) relay does not even check rules; blocked relay is not recorded as a message
   error.
2. With no rules or no matching rule nothing is sent; the decision for each recipient goes to the log
   (`Relay rule decision ...`).
3. The relay SMTP client factory returns `null` without consent, so no code can connect around relay.

The API for the Administrator returns `409` "External relay and delivery are disabled" (no consent) or "Blocked by relay
rules" (no rules or an address not allowed). A User has no access to these endpoints at all (`403`).

## Relay of many messages and raw EML (ADR-049)

Relaying selected messages (`POST /api/messages/bulk/relay`) and sending a ready `.eml` file
(`POST /api/messages/send/raw`) go through the same rules as a single relay and Compose; with raw EML
every sender (envelope, `From`, `Sender`) is checked separately. Details:
[api-send-import-bulk.md](api-send-import-bulk.md).

## How to turn it on

- Panel: Settings → **Message Relay** → "Allow external relay and delivery" (saving needs confirmation); then the
  **Relay rules** tab, where each rule has its own server, login, password and sender address. The Administrator's top bar shows
  `External relay: OFF/ON`.
- CLI `--relayenabled`, environment variable `RelayOptions__Enabled=true` (then locked in the panel). Rules are in the database and are set
  only by the panel or the API.

Every turning on/off is in the audit log (`settings.relay.enabled_changed`), and Diagnostics and
`verify-installation.ps1` warn when relay is on.

## Notes

- The relay password (`RelayPassword`) is never returned by the API (not even to the Administrator); an empty field on
  save = "unchanged".
- The `Received` headers, the EHLO name and the From header are set by the sender, so they can be forged. For trusted sources
  use `SOURCE_IP`; treat the other conditions as a convenience, not a safeguard.
- The TUI (`--tui`) has no consent switch and no rules; the auto-relay field in the TUI no longer has any meaning.
