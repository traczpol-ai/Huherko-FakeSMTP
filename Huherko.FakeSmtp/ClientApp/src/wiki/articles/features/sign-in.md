---
title: Sign in and sign out
summary: Password, passkey and Microsoft sign-in, session length and lock-out.
order: 10
keywords: login, logon, session, lockout, password, logowanie, wylogowanie, blokada konta, hasło
related: change-password, passkeys, entra-id, users, first-start
features: UI.login_logout, UI.login_errors, AUTH.accounts_passwords
where: start page of the panel
access: every enabled account
requires: an account created by an administrator
status: partly-verified
statusNote: Microsoft sign-in is tested with a simulated identity provider, not with a real tenant.
---
The panel and the API always require sign-in. There is no self-registration: an administrator creates the accounts.

![Sign-in page](wiki/login.png)

## Step by step

1. Open the address of the server, for example `http://127.0.0.1:5000`.
2. Type your user name and password and press **Sign in**.
3. If your account needs a [passkey](wiki:passkeys), confirm with your device.
4. If the password is temporary, choose a new one. Until then the server refuses everything else.
5. The message list opens.

With Microsoft Entra ID press **Sign in with Microsoft** instead. The button exists only if an administrator [set it up](wiki:entra-id).

To sign out, open the user menu and choose **Sign out**. The session also ends on the server.

## Options and defaults

| Property | Value |
| --- | --- |
| Length of a session | 8 hours without activity; activity extends it |
| Failed attempts before the lock | 5 in a row, counted together for web, SMTP, IMAP and POP3 |
| Length of the lock | 5 minutes, or until an administrator unlocks the account |

A session also ends when the password, role or permissions of the account change or when it is disabled.

## Example

The person `alice` got a temporary password from the administrator. After the first sign-in the page "Change password" opens. Alice types the temporary password and a new one twice, and then sees the messages of the own access rules.

## Problems and fixes

| Message | Meaning and fix |
| --- | --- |
| "Invalid login or password, or the account is temporarily locked." | wrong login, wrong password, or a locked account; the text is the same on purpose. Wait 5 minutes or ask an administrator |
| "Password sign-in is disabled. Use Microsoft sign-in." | the administrator allows only Microsoft sign-in for users |
| "Microsoft sign-in was not completed. Ask an administrator to link your account." | your account is not linked to your Microsoft account |
| "There is no administrator yet." | open the [setup page](wiki:first-start) |
| "Missing or invalid antiforgery token" | reload the page and try again |
| 429 | too many attempts from your address; wait a minute |

## Limitations

- There is no "remember me" and no password reset by e-mail; an administrator sets a new temporary password.
- One session cookie for each browser: two accounts at the same time need two browsers or a private window.

## Security

The cookie `fakesmtp.auth` is HttpOnly and SameSite=Strict, and Secure over HTTPS. Over plain `http` the password can be read on the network, so use [HTTPS](wiki:panel-https). Every attempt is in the [audit log](wiki:audit-log).
