---
title: Other settings
summary: Options for the browser, desktop app, relay, passkeys and Entra ID.
order: 30
admin: true
keywords: ClientOptions, RelayOptions, DesktopOptions, Passkeys, Entra, page size, ustawienia klienta
related: server-settings, appearance, relay, passkey-policy, entra-id
features: CONFIG.option_catalog
---
## Browser defaults

Section `ClientOptions`. These are the values for browsers in which nobody has chosen anything yet. Each person can change them, see [Appearance](wiki:appearance).

| Setting | Default | Meaning |
| --- | --- | --- |
| `PageSize` | `30` | messages on one page |
| `AutoViewNewMessages` | `false` | opens a new message automatically |
| `DarkMode` | `follow` | `follow` (system), `dark` or `light` |
| `InvertPreviewInDarkMode` | `true` | dark preview of messages without own dark colours |

## Relay

Section `RelayOptions`.

| Setting | Default | Argument | Meaning |
| --- | --- | --- | --- |
| `Enabled` | `false` | `--relayenabled` | main switch for all outgoing mail, see [Relay](wiki:relay) |
| `CheckCertificateRevocation` | `true` | none | asks whether the certificate of the target server was revoked |
| `SslCipherSuitesPolicy` | empty | none | allowed TLS cipher suites, separated by commas; not on Windows |

These options belong to old versions. The server is now set in each [relay rule](wiki:relay-rules).

| Setting | Argument | State |
| --- | --- | --- |
| `SmtpServer`, `SmtpPort`, `TlsMode`, `Login`, `Password`, `SenderAddress` | `--relaysmtpserver=`, `--relaysmtpport=`, `--relaytlsmode=`, `--relayusername=`, `--relaypassword=`, `--relaysenderaddress=` | **deprecated**: copied once into rules without a server |
| `AutomaticEmails`, `AutomaticEmailsString`, `AutomaticRelayExpression` | `--relayautomaticallyemails=` | **ignored** |

## Desktop app

| Setting | Default | Meaning |
| --- | --- | --- |
| `DesktopOptions:MinimiseToTrayIcon` | `false` | see [Desktop app](wiki:desktop-app) |

## Passkeys

| Setting | Default | Meaning |
| --- | --- | --- |
| `Passkeys:RpId` | host name of the address in the browser | domain to which passkeys belong |
| `Passkeys:Origins` | address in the browser | list of allowed addresses, for example `https://mail-test.example` |
| `Passkeys:RpName` | name of the instance | name that the browser shows |
| `Passkeys:RequireDeviceBound` | `true` | refuses passkeys that are copied to a cloud |

See [Require passkeys](wiki:passkey-policy).

## Entra ID secrets

The tenants are set in the panel. Only the secrets are in the configuration, best as environment variables.

| Setting | Meaning |
| --- | --- |
| `Entra:Tenants:0:TenantId` | tenant to which the secret belongs |
| `Entra:Tenants:0:ClientSecret` | secret of the application |
| `Entra:ClientSecret` | older form, for the first tenant |

See [Microsoft Entra ID](wiki:entra-id).
