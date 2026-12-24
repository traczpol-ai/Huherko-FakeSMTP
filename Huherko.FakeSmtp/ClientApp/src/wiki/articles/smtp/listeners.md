---
title: Listeners
summary: Open more ports and addresses for SMTP, IMAP and POP3.
order: 70
admin: true
keywords: listener, port, address, bind, imaps, 993, nasłuch, porty, adres
related: mail-tls, smtp-server, access-rules, tls-certificate, diagnostics-screen
features: SMTP.extra_listener, UI.listeners_form, CONFIG.port_conflict
where: Settings, Listeners
access: Administrator
requires: a free port
status: verified
---
Each protocol has one default listener that comes from the settings. Here you add more, for example SMTP for a partner on port 2526 or IMAP with TLS on port 993.

## Step by step

1. Open Settings, **Listeners** and press **New listener**.
2. Type a name and choose protocol, address, port and TLS.
3. Press **Check**. The server tests whether it can open the port, without changing anything.
4. Press **Save**. The state changes to **Running**.
5. On Windows adjust the firewall with `update-firewall-rules.ps1`.

## Options and defaults

| Field | Rules |
| --- | --- |
| Name | unique, up to 64 characters |
| Protocol | SMTP, IMAP or POP3 |
| Bind address | `0.0.0.0` or `::` for all, `127.0.0.1`, or an IP address of this computer; no host names |
| Port | 1 to 65535, not used by another enabled listener |
| TLS | None, STARTTLS (STLS for POP3), Implicit TLS; a new IMAP or POP3 listener starts with STARTTLS, and None asks you to accept the risk |
| Enabled | a disabled listener keeps its settings but opens no port |

| State | Meaning |
| --- | --- |
| Running | accepts connections |
| Stopped | switched off for now |
| Disabled | not enabled |
| Failed | could not start; the column shows the reason |

The default listeners are marked **Settings** and cannot be edited here; **Change in Settings** leads to the right tab.

## Example

IMAP with TLS from the first byte on port 993, while the default IMAP listener is off:

1. New listener: name `IMAPS`, protocol IMAP, address `0.0.0.0`, port `993`, Implicit TLS.
2. Settings, **IMAP Server**: empty the port and save.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| "AddressAlreadyInUse" | another program or listener has the port |
| The address is refused | it does not belong to this computer |
| "The previous configuration keeps running" | the new values could not be started; nothing was changed |
| `409` when saving | another administrator changed the listener: refresh and repeat |
| It runs, but other computers cannot connect | firewall |

## Limitations

- All listeners use the same certificate and the same sign-in rules.
- The program does not change the firewall by itself.
- A change of the server settings restarts SMTP and IMAP and cuts their connections.

## Security

The [access rule](wiki:access-rules) `SMTP_LISTENER` gives access by the port on which a message arrived. This works well with one port for each team or application. Changes are recorded as `listener.created`, `listener.updated` and `listener.deleted`.
