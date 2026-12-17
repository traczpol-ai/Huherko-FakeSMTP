# Passkeys (WebAuthn) for local accounts

An administrator can require a **passkey** as a second sign-in factor for a local account. A passkey is phishing-resistant: the browser
signs a challenge only for the exact web address it was registered for, so a look-alike site cannot reuse it. See ADR-076 for the design.

## Who it applies to

| Account | Passkey |
|---|---|
| Local account, role User | can be required by an administrator, can register passkeys |
| Administrator account | **never** required, cannot register passkeys (so it cannot be locked out) |
| Microsoft Entra ID account | not used (Entra does its own MFA) |

## Which authenticators work

Any WebAuthn authenticator that **keeps the key on the device**: Windows Hello, Microsoft Authenticator (device-bound passkey on the phone), a phone through the
QR-code/Bluetooth "hybrid" flow when the phone key is device-bound, or a FIDO2 security key. The server always asks for user verification (PIN, fingerprint
or face) and does not request attestation.

**Device-bound only (default).** Passkeys that the provider can sync between devices or to the cloud (iCloud Keychain, Google Password Manager, most
password managers) are refused when registered, with a message saying so. Set `Passkeys:RequireDeviceBound` to `false` to accept them too (they are then
marked **Synced**). After switching to device-bound, a synced passkey registered earlier stops working and does not count: the user signs in with the
password, is taken to the setup page, registers a device-bound passkey and removes the old one.

## Requiring passkeys for everyone (global switch)

Settings > **Passkeys** has **Require a passkey for all local users**. The effective requirement of an account is the global switch **or** its own flag
(Users, Edit). It covers enabled local accounts with the User role; administrators, Entra ID accounts and API tokens are exempt. Turning it on ends the
open web sessions of those accounts; each user then signs in with the password, registers a passkey if they have no usable one and from then on confirms
every sign-in with it. Turning it off leaves per-user requirements as they are. The tab also shows (read-only) whether only device-bound passkeys are accepted,
and counts how many users still have no passkey. The change is audited (`settings.passkeys.updated`).

## For administrators

1. Users tab, **Edit** the account, tick **Require a passkey (phishing-resistant MFA) at sign in**, Save. The user's open sessions end.
2. The user signs in with the password. With no passkey yet the session is limited to the setup page ("Set up a passkey"); after registering one
   the panel opens. From then on every sign-in is password + passkey.
3. The **Users** table shows "Passkey required (n)" with the number of registered passkeys.
4. **Reset passkeys** removes all passkeys of an account (lost device) and ends its sessions. Untick the requirement to stop requiring it.

## For users

User menu, **Passkeys**: add (give it a name such as "Work laptop (Windows Hello)"), see when it was last used, remove. While the requirement is on you
cannot remove your last passkey; add another first. Register at least two (for example Windows Hello and a phone) so a lost device does not lock you out.

## What is not covered

IMAP, POP3 and SMTP have no second step, so for an account that **requires a passkey** (per user or globally; administrators are exempt) password sign-in is **refused**
on all three protocols, even with the correct password (audit reason `passkey_required_use_oauth2`). Mail clients sign in with **OAuth2 (XOAUTH2)** instead and use an
**API token** of the account as the access token: user name = the account login, "password" = the token (`fakesmtp_...`). Create the token in the web UI
(this needs a passkey sign-in). Supported on IMAP (`AUTHENTICATE XOAUTH2`), POP3 (`AUTH XOAUTH2`, advertised as `SASL XOAUTH2` in CAPA) and SMTP (`AUTH XOAUTH2`; the
mechanism must be in the enabled SMTP auth types). A revoked or expired token, a token of another account, a disabled or locked account and an account that must
change its password are all refused. **API tokens keep working without MFA**, and Entra ID sign-in is unchanged.

## Configuration

WebAuthn needs HTTPS (see [panel HTTPS](HTTPS-TLS-SSL-for-the-web-interface.md)) or `localhost`. By default the RP ID is the host name of the request and the
origin is `scheme://host[:port]`, so a passkey works only under the name used when it was created. Settings (appsettings, `settings.json` or environment
variables such as `Passkeys__RpId`):

| Setting | Meaning |
|---|---|
| `Passkeys:RpId` | RP ID, a registrable suffix of every host name used (for example `example.com` for `mail.example.com` and `fakesmtp.example.com`). Changing it invalidates registered passkeys. |
| `Passkeys:Origins` | List of allowed origins, exactly `https://host[:port]`. Use it behind a reverse proxy or with several names. |
| `Passkeys:RpName` | Name shown by the authenticator (default: product name). |
| `Passkeys:RequireDeviceBound` | Default `true`: refuses passkeys that can be synced between devices. `false` accepts them. |

## Audit

`passkey.registered`, `passkey.registration_failed`, `passkey.removed`, `passkey.reset`, `passkey.login.succeeded`, `passkey.login.failed`, `settings.passkeys.updated`; see [audit](audit.md).

## Limits

Tested with a software authenticator and the real server-side verification; Windows Hello, Microsoft Authenticator and security keys must be tried on real devices.
A first passkey is registered after the password alone, so a stolen password lets an attacker register a passkey before the owner does; reset passkeys if that is suspected.
