---
title: Relay rules
summary: Decide which messages leave, through which server, with which login and sender.
order: 60
admin: true
keywords: relay rules, conditions, forward, redirect, block, smart host, SENDER_EMAIL, RECIPIENT_DOMAIN, reguły przekazywania, warunki
related: relay, object-groups, access-expressions, relay-messages, audit-log
features: RELAY.rules_engine, UI.relay_rules_form, UI.relay_rules_form_xunit
where: Settings, Relay rules
access: Administrator, only in the browser
requires: relay switched on
status: verified
---
There are no rules at the start, so nothing leaves the server even when relay is on.

## Step by step

1. Open Settings, **Relay rules** and press **Add rule**.
2. Type a name and choose the action and the scope.
3. For Forward and Redirect type the server, the port and the TLS mode, and a login and password if the server needs them.
4. Write the condition, for example `SENDER_DOMAIN = example.com`.
5. Move the rule to the right place with the arrows. The first matching rule decides.
6. Open **Test rules**, type a sender and recipients and press **Test**. Nothing is sent.
7. Press **Save rules**.

## Options and defaults

| Field | Values | Default |
| --- | --- | --- |
| Name | up to 100 characters | required |
| Enabled | a disabled rule is saved but ignored | on |
| Action | **Forward** to the recipient, **Redirect** to other addresses, **Block** | Forward |
| Scope | **Automatic**: mail received over SMTP; **Manual**: Relay, Reply, Compose; **Both** | Both |
| Send via server | IP address or DNS name | required for Forward and Redirect |
| Port | 1 to 65535 | 25 |
| TLS | None, Auto, SslOnConnect, StartTls, StartTlsWhenAvailable | Auto |
| Login, Password | empty = no authentication | empty |
| Sender address | replaces the envelope sender and the From header | empty = original sender |

The password is never shown again. An empty field keeps it. If you change the server, type the password again.

## Conditions

| Field | Compared with |
| --- | --- |
| `SENDER_EMAIL` | envelope sender or From header |
| `SENDER_DOMAIN` | domain of the envelope sender or of the From header |
| `RECIPIENT_EMAIL` | the recipient that is being decided |
| `RECIPIENT_DOMAIN` | the domain of that recipient |
| `SOURCE_IP` | address of the computer that sent the message to this server |
| `SOURCE_HOST` | name that this computer gave in EHLO |
| `RELAY_HOST` | any server name in the `Received` headers |
| `RELAY_IP` | any address in the `Received` headers |

- Join conditions with `AND`, `OR` and parentheses. `NOT` does not exist; use a Block rule above.
- Domains and names match exactly, or all subdomains with `*.example.com` (without `example.com` itself).
- Addresses are single IP addresses or networks such as `10.0.0.0/8`.
- `FIELD IN name` or `FIELD = $name` uses an [object group](wiki:object-groups).

## How the decision is made

1. Every recipient is checked separately, from the first rule to the last.
2. The first enabled rule with the right scope and a true condition decides.
3. Without a matching rule the message does not leave.

A manual message (Reply, Compose, Relay to given addresses) is sent only if **every** address matches a Forward rule.

## Example

Two rules in this order: nothing may go to the domain of a customer, and mail of the build servers goes to the team.

```
1  Block    Both       RECIPIENT_DOMAIN = customer.example
2  Forward  Automatic  SENDER_DOMAIN = build.example AND SOURCE_IP = 10.0.0.0/8   via smtp.team.example:587, StartTls
```

## Problems and fixes

| Problem | Fix |
| --- | --- |
| "The relay rules have changed since they were read." | another administrator saved first: press **Reload** and repeat your change |
| Saving is refused because of the server | the server is missing, or it is a listener of this instance, which would create a loop |
| A rule is marked as never reached | an earlier rule has the same condition and scope: change the order |
| A manual message is blocked although a rule exists | the rule has the scope Automatic, or uses `SOURCE_` or `RELAY_` fields, which a new message does not have |
| "Old auto-relay settings ... are set but ignored" | rebuild their effect with rules and remove them from the settings file |

## Limitations

- The rules cannot be read or changed with an API token, only in a browser session.
- Renaming or deleting an object group that a rule uses is refused.

## Security

The From header, the EHLO name and `Received` headers come from the sender and can be forged. Use `SOURCE_IP` for a decision that matters. The passwords are stored in the database in readable form, so protect the [data directory](wiki:data-directory). Every save is recorded as `settings.relay.rules_replaced`, without passwords.
