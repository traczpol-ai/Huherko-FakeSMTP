# Installation and first start

## Requirements

- The Windows package from CI (`huherko-fakesmtp-win-x64-<version>.zip`) and the MSI installer are self-contained
  (since 1.0.5): they carry their own .NET 11 runtime, so nothing has to be installed on the server.
  On Windows this is the recommended route, described in [Windows deployment](windows-deployment.md) and
  [MSI installer](msi-installer.md).
- Running from source or on Linux: .NET SDK 11 (`net11.0`) and Node.js 26 LTS (the SPA is built with Vite; minimum 20.19).
- A browser that supports `iframe sandbox` and CSP (any current one).

## Building from source

```bash
dotnet build Huherko.FakeSmtp -c Release          # also builds ClientApp (npm install + vite build)
cd Huherko.FakeSmtp && dotnet bin/Release/net11.0/Huherko.FakeSmtp.dll
```

A program started from `bin` must have `Huherko.FakeSmtp` as its working directory (that is where `wwwroot` is). After
rebuilding the SPA the first `dotnet build` may report stale static web assets; the second build passes.

Windows package: `dotnet publish Huherko.FakeSmtp -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true`.

## Data directory

By default `%APPDATA%\HuherkoFakeSMTP` (Windows) or `~/.config/HuherkoFakeSMTP` (Linux); change it with
`--baseappdatapath=<directory>`. The Windows service installed by the script uses `C:\ProgramData\HuherkoFakeSMTP`.
The directory contains:

| File | Contents | Protection |
|---|---|---|
| `database.db` | messages, accounts (PBKDF2 hash, no passwords), ACL rules, listeners, audit | directory ACL |
| `appsettings.json` | settings saved from the panel (Settings) | directory ACL |
| `session-keys/` | keys of the session cookies (Linux, macOS) | encrypted with a certificate outside this directory |
| `bootstrap-token.txt` | one-time token for creating the administrator, only while there is none | `0600` / ACL without inheritance |
| `initial-admin-password.txt` | generated one-time password of the first administrator, only until it is changed | `0600` / ACL: SYSTEM, Administrators, service account |

On Linux and macOS the program creates the certificate for the session keys at the first start, in
`~/.local/share/HuherkoFakeSMTP-keys` (`SessionKeys:CertificateDirectory`; `/fakesmtp-keys` in Docker). An own PFX file can be set with
`SessionKeys:CertificatePath` and `SessionKeys:CertificatePassword`. Losing or replacing the certificate only means that
everybody signs in again. On Windows the system encrypts these keys.

## First administrator (bootstrap)

Every installation ends with an administrator (ADR-097). The MSI wizard and `install-service.ps1` ask for the password. Where nobody
can be asked (silent MSI without `ADMIN_PASSWORD`, a session without a console, the first start of a container) the account `admin`
gets a random one-time password in `initial-admin-password.txt` in the data directory. It has to be changed at the first sign-in,
and the file is deleted then. Existing accounts are never changed. Only a program started by hand has no installation step:

Bootstrap is open until the database has an administrator. After the first administrator is created it closes for
good (also if the administrator is deleted later). Three ways to create it by hand:

1. **CLI (recommended on a server):** `Huherko.FakeSmtp --bootstrap-admin --admin-user admin`. The password and its
   confirmation come only from stdin (interactively without echo, or two redirected lines). Arguments such as
   `--admin-password` are rejected. `--generate-password` asks nothing and creates the one-time password described above. Exit codes: 0 created, 1 invalid data, 2 bootstrap closed, 64 usage error.
2. **`/setup` page from the same computer:** `http://localhost:5000/setup`. The request must be local (loopback,
   `Host` header = localhost/loopback IP, no proxy headers).
3. **`/setup` page remotely with a token:** the token from `bootstrap-token.txt` typed into the form (not into the URL).

Password policy: 12–256 characters, no leading or trailing spaces, no trivial passwords, simple sequences or
repetitions, and no login inside the password.

The Windows installer (`install-service.ps1`; the login is fixed: `admin`) performs step 1 itself.

## Recovering administrator access

When no administrator can sign in (forgotten password, account disabled, locked, or the role removed), run on the
server, with the same data directory as the service:

```
Huherko.FakeSmtp --reset-admin-password --admin-user admin [--baseappdatapath=<data directory>]
```

The password and its confirmation come only from stdin, as with bootstrap. The account becomes an active, unlocked
administrator with the new password (without a forced change); if the login does not exist, a new administrator is
created. Its web sessions are invalidated and a `user.admin_recovered` event goes to the audit (CLI channel). The
command does not exist in the web UI or API: it works only for someone with access to the program and the database
file on the server. Exit codes: 0 done, 1 invalid data, 64 usage error. A running service does not have to be stopped.

## Signing in

The web UI and the whole API always require sign-in (`WebAuthenticationRequired` is ignored). The session is the
`fakesmtp.auth` cookie (HttpOnly, SameSite=Strict, Secure over HTTPS), valid for 8 h with sliding renewal. Five
failed attempts in a row lock the account for 5 minutes (one counter shared by web, IMAP and POP3). An account with
a temporary password must change it at the first sign-in; until then it cannot sign in over IMAP/POP3 either.

## Updating

Database migrations run at startup. At the first start after updating from upstream, existing messages get their
ACL fields in the background (`MessageAclBackfillService`); until then they are invisible to ordinary users. On
Windows an update means running `install-service.ps1` again from the new package (data and accounts stay).
Before updating, back up `database.db` (best with the service stopped).

## Docker

The upstream image still builds (`Dockerfile.linux`), but the fork has not been tested in it as a multi-user
deployment. With Docker: a volume for the data directory, the one-time password of `admin` from `initial-admin-password.txt`
(or `--bootstrap-admin` through `docker run -i` from stdin before the first start),
and the panel behind a reverse proxy with TLS. Details in [Known limitations](limitations.md).

The Linux images run as the unprivileged `app` user and listen on 8080 (web), 2525 (SMTP), 1143 (IMAP) and 1110 (POP3);
`docker-compose.yml` maps them to 5000, 25, 143 and 110. With `docker run` use for example
`-p 5000:8080 -p 25:2525 -v fakesmtp-data:/fakesmtp -v fakesmtp-keys:/fakesmtp-keys`. The data directory is `/fakesmtp/HuherkoFakeSMTP` inside the volume;
the second volume holds the certificate for the session keys.

Images (the application is published framework-dependent, so the image must contain the ASP.NET Core Runtime 11):

- Linux: `Dockerfile.linux` (x64) and `Dockerfile.linux.arm64`, base `mcr.microsoft.com/dotnet/aspnet:11.0`.
- Windows: `Dockerfile.windows.ltsc2025`, base `mcr.microsoft.com/dotnet/aspnet:11.0-nanoserver-ltsc2025`
  (Windows Server 2025 host). The `ltsc2019` and `ltsc2022` images were removed: Microsoft does not publish .NET 11
  for those Nano Server versions, and the earlier files were based on plain `nanoserver` without the .NET runtime,
  so after switching to framework-dependent publishing the program would not start in them.
