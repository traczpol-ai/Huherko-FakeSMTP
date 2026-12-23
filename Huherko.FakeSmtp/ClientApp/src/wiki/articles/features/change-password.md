---
title: Change your password
summary: Change the password of your own account and the rules for passwords.
order: 20
keywords: password, policy, change, hasło, zmiana hasła, polityka haseł
related: sign-in, users, api-tokens
features: AUTH.accounts_passwords, UI.user_role_view
where: user menu, Change password
access: every signed-in account with a password
requires: the current password
status: verified
---
You use the same password for the panel, SMTP, IMAP and POP3.

## Step by step

1. Open the user menu and choose **Change password**.
2. Type the current password, the new one and its confirmation.
3. Press **Change password**. Your other web sessions end; the current one stays.
4. Type the new password in your mail program as well.

## Options and defaults

| Rule | Value |
| --- | --- |
| Length | 12 to 256 characters |
| Not allowed | space at the start or end, control characters, common passwords, simple sequences, one or two repeated characters, the login inside the password, the current password |

There is no rule for digits or special characters and no expiry date.

## Example

`correct horse battery staple` is accepted. `Password123!` is refused as a trivial password.

## Problems and fixes

| Message | Fix |
| --- | --- |
| "The current password is incorrect." | after five failures the account is locked for 5 minutes |
| "The new password and its confirmation do not match." | type both again |
| "The password is on the list of trivial passwords." | choose a longer, unusual one |

## Limitations

Accounts of [Microsoft Entra ID](wiki:entra-id) have no password here. Change it at Microsoft.

## Security

The server stores only a hash. A change does **not** end [API tokens](wiki:api-tokens); revoke them if you suspect a leak. The change is recorded as `auth.password.changed`.
