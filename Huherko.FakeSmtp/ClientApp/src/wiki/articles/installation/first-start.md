---
title: First start and first administrator
summary: Create the administrator, sign in and do the first configuration.
order: 60
keywords: bootstrap, setup, first administrator, admin, token, bootstrap-token, pierwsze uruchomienie, administrator, hasło
related: sign-in, users, access-rules, relay, tls-certificate
features: AUTH.bootstrap_setup
---
As long as the database has no administrator, the server is in setup mode. Setup mode closes for good once an administrator exists.

## Create the first administrator

Choose one way.

### Command line

```bash
Huherko.FakeSmtp --bootstrap-admin --admin-user admin
```

The program asks for the password and its confirmation. In a script give them as two lines on standard input. A password as an argument is refused.

| Exit code | Meaning |
| --- | --- |
| 0 | created |
| 1 | invalid data, for example a weak password |
| 2 | setup is closed: an administrator exists |
| 64 | wrong use of the command |

### Setup page on the same computer

Open `http://localhost:5000/setup`, type the login and the password twice. The request has to come from this computer, without a proxy.

### Setup page from another computer

Open `/setup` and type the one-time token from the file `bootstrap-token.txt` in the [data directory](wiki:data-directory) into the form. Never put the token into the address.

> [!NOTE]
> The Windows installer creates the administrator itself. The login is always `admin`.

## Password policy

12 to 256 characters, no space at the start or end, no common password, no simple sequence or repetition, and the login may not be part of it.

## First configuration

1. Sign in and create the accounts: [Users](wiki:users).
2. Give each user [access rules](wiki:access-rules). Without rules a user sees nothing.
3. Send a test message, see [SMTP server](wiki:smtp-server#example).
4. Install a [TLS certificate](wiki:tls-certificate) before people sign in over the network.
5. Set [retention](wiki:retention), so that the database does not grow without a limit.
6. Go through the [security checklist](wiki:security-checklist).
7. Create a second administrator as a spare.

## Recover the administrator access

When no administrator can sign in, run this on the server with the data directory of the service. The service may keep running.

```powershell
& "$env:ProgramFiles\HuherkoFakeSMTP\Huherko.FakeSmtp.exe" --reset-admin-password --admin-user admin --baseappdatapath=C:\ProgramData\HuherkoFakeSMTP
```

The account becomes an active administrator with the new password; a missing account is created. Its web sessions end, and the audit log gets the event `user.admin_recovered`. This function does not exist in the panel or the API.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| The sign-in page says that there is no administrator | create one as described above |
| "Administrator bootstrap is closed" | an administrator exists; use the recovery command |
| The setup page refuses the request | it came from another computer or through a proxy: use the token |
| "CLI bootstrap requires a persistent database" | the database is in memory (`--db=""`): use the setup page after the start |
