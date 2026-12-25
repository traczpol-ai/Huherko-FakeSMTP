# Huherko FakeSMTP as a Windows service

License and origin: the program is based on smtp4dev (BSD 3-Clause license, full text in `LICENSE.md` in the package).

Stage 12, architecture decision ADR-032 (`docs/customization/ARCHITECTURE-DECISIONS.md`).

## Package

CI (`.github/workflows/fork-windows-package.yml`) builds `huherko-fakesmtp-win-x64-<version>.zip` (+ `.sha256`):

```
huherko-fakesmtp-win-x64-<version>\
  app\                       self-contained win-x64 program (no .NET needed)
  install-service.ps1        install and update
  update-firewall-rules.ps1  synchronize firewall rules with the listeners
  verify-installation.ps1    installation check (PASS/WARN/FAIL)
  uninstall-service.ps1      uninstall
  FakeSmtpDeployment.psm1    shared functions
  LICENSE.md                 BSD 3-Clause license (copyright notice of the base project), required for redistribution
```

The same program is also in the MSI installer (`HuherkoFakeSMTP-<version>-x64.msi`, wizard and silent install for Intune/GPO/SCCM),
which calls these scripts: [`docs/msi-installer.md`](../../docs/msi-installer.md).

Requirements: Windows Server 2016+ / Windows 10+, **PowerShell 7+ (`pwsh`)** (no .NET installation needed: the program is self-contained), console started as administrator.
Windows PowerShell 5.1 (`powershell.exe`) is not supported (owner's decision); the scripts have
`#Requires -Version 7.0` and stop with a message on 5.1. Install pwsh with `winget install --id Microsoft.PowerShell`
or the MSI from https://aka.ms/powershell-release?tag=lts. Check the hash before unpacking: `Get-FileHash .\huherko-fakesmtp-win-x64-*.zip -Algorithm SHA256`.
Unblock files downloaded from the internet: `Get-ChildItem -Recurse | Unblock-File`.

## Installation

In `pwsh` started as administrator:

```powershell
.\install-service.ps1
```

The script asks for `Administrator Password` and `Confirm Password` (without echo). The password reaches
`Huherko.FakeSmtp.exe --bootstrap-admin` only through the process's stdin: it is not in arguments, environment
variables, files, logs or command history. The password policy is the same as in the panel (minimum length, must not contain the login).

What the installer does:

| Step | Details |
|---|---|
| Program | copies `app\` to `-InstallDir` (default `C:\Program Files\HuherkoFakeSMTP`), ACL: SYSTEM and Administrators full control, Users read; the scripts go to `<InstallDir>\deploy` |
| Service | name `HuherkoFakeSMTP`, automatic start, restart after failure (1 min, 1 min, 5 min), command line `"<exe>" --service "--baseappdatapath=<DataDir>"` |
| Service account | by default the virtual `NT SERVICE\HuherkoFakeSMTP` (no password, no administrator rights). Others: `-ServiceAccount LocalService`, `NetworkService`, a gMSA `DOMAIN\account$`, or `DOMAIN\account -ServiceCredential (Get-Credential)` (the account needs the "Log on as a service" right). LocalSystem is rejected |
| Data | `-DataDir` (default `C:\ProgramData\HuherkoFakeSMTP`): the SQLite database (accounts with password hashes, rules, listeners, messages), the user's `appsettings.json`, the bootstrap token. ACL without inheritance: SYSTEM, Administrators, the service account (Modify) |
| Settings | only those given explicitly: `-WebUrls`, `-SmtpPort`, `-BindAddress`; written to `<DataDir>\appsettings.json` (the same file the Settings panel changes) |
| IMAP and POP3 | **off by default** (the first installation writes `ImapPort`/`Pop3Port` = `null`). Turn on deliberately: `-EnableImap` (143), `-EnablePop3` (110) or `-ImapPort`/`-Pop3Port <port>`; turn off: `-DisableImap`/`-DisablePop3`. Reinstalling without these parameters does not change their state (for example when turned on in the panel) |
| TLS certificate | `-TlsCertificatePath <file.pfx>` imports the certificate into `LocalMachine\My` (non-exportable key, read access for the service account) and turns on STARTTLS for SMTP (IMAP and POP3 are encrypted in every installation, without this file with a self-signed certificate); the PFX password only interactively, through `-TlsCertificatePassword` (SecureString) or `-TlsCertificatePasswordFromStdin`, stored nowhere; `-TlsMode None/StartTls/ImplicitTls`. Reinstalling without these parameters keeps the certificate. Details: [MSI installer](../../docs/msi-installer.md#tls-certificate-from-a-pfx-file) |
| Administrator | always `admin`, only when bootstrap is open (no administrator yet). Reinstalling does not change accounts |
| Firewall | group `HuherkoFakeSMTP`: one rule per port, TCP only, only the Huherko FakeSMTP program, only `-FirewallRemoteAddress` (default `LocalSubnet`) and the `-FirewallProfile` profiles (default Domain, Private). Any, Internet, `0.0.0.0/0` are rejected. Listeners on loopback get no rule |
| Check | service start and `verify-installation.ps1` |

Unattended installation (for example from a secret vault), without a password on the command line:

```powershell
$cred = Get-Credential admin          # or a PSCredential from SecretManagement
.\install-service.ps1 -AdminCredential $cred -SmtpPort 25 -FirewallRemoteAddress 10.20.0.0/16,10.30.5.10   # SMTP only
.\install-service.ps1 -EnableImap -FirewallRemoteAddress 10.20.0.0/16,10.30.5.10                       # later: turn on IMAP
```

From automation tools (the MSI installer does this) the password can be given as one line on standard input:
`-AdminPasswordFromStdin`.

With `-GenerateAdminPassword`, or when nobody can be asked (`pwsh -NonInteractive`), the program creates a random one-time password and
saves it in `<DataDir>\initial-admin-password.txt` (SYSTEM, Administrators and the service account only). It has to be changed at the
first sign-in, and the file is deleted then. `-SkipBootstrap` is obsolete and works the same: no installation ends without an administrator.

`install-service.ps1` exit codes: `0` success, `10` invalid parameters (before
any change), `11` the administrator was not created, `12` post-install verification found an error, others = unexpected
error. The cause is in the `ERROR (<code>): ...` line on stderr.

Update: run `install-service.ps1` from the new package. Parameters not given (`-DataDir`, `-ServiceAccount`,
`-FirewallRemoteAddress`, `-FirewallProfile`, `-SkipFirewall`) are taken from the previous installation (`deployment.json`),
so running it again neither moves data nor resets the firewall. The service is stopped,
the program replaced, data and accounts stay. The administrator login is fixed (`admin`); `-AdminUser` is ignored with a warning. Nothing is asked when bootstrap is closed.

By default the web panel listens only on `http://127.0.0.1:5000` (stage 10b). Panel remotely: `-WebUrls "https://*:443"`
with a Kestrel certificate or a reverse proxy with TLS; for a remote `http://` the installer warns that passwords travel in clear text.

## After adding a listener in the panel

The service runs without administrator rights and does not change the firewall by itself. After adding, changing or
removing a listener (the Listeners tab) or changing ports in Settings:

```powershell
& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\update-firewall-rules.ps1"          # -WhatIf shows the changes
& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\update-firewall-rules.ps1" -FirewallRemoteAddress 10.20.0.0/16
```

The script reads the effective listeners through `Huherko.FakeSmtp.exe --deployment-info` (JSON without passwords, tokens and messages)
and brings the rule group into line. `verify-installation.ps1` reports missing rules as FAIL.

## Verification

```powershell
& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\verify-installation.ps1"
```

It checks: the service (running, automatic start, account, command line without secrets), the ACLs of the program and data directories,
closed bootstrap and no token file, relay off, that every enabled listener is listening through the service process,
the SMTP 220 greeting, firewall rules (complete, no Any), and the web panel (responds, `/api/messages` without signing in = 401).
Exit code 1 on any FAIL; `-PassThru` returns objects.

## Uninstall

```powershell
& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\uninstall-service.ps1"             # removes everything, also the database, settings and imported certificate (asks for confirmation)
& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\uninstall-service.ps1" -KeepData   # keeps the data directory and the certificate
```

## Troubleshooting the service

- The virtual account `NT SERVICE\HuherkoFakeSMTP` and gMSAs are set with `sc.exe config <service> obj= <account>` without a password
  (the SCM then requires a NULL password; `Win32_Service.Change` with an empty password ends with code 22). Manually:
  `sc.exe config HuherkoFakeSMTP obj= "NT SERVICE\HuherkoFakeSMTP"`.
- Service state: `sc.exe qc HuherkoFakeSMTP`, `sc.exe qsidtype HuherkoFakeSMTP`, the Application log (source `HuherkoFakeSMTP`,
  registered by the installer) and the System log (Service Control Manager).
- After the start, `verify-installation.ps1` waits up to 60 s (`-StartupTimeoutSeconds`) for the service to open its ports.

## Recovering access

Bootstrap closes for good after the first administrator is created (ADR-018). When nobody
can sign in any more, use `Huherko.FakeSmtp.exe --reset-admin-password --admin-user admin --baseappdatapath=<DataDir>` in an elevated console.

## Script tests

```powershell
./deploy/windows/tests/Invoke-ScriptAnalysis.ps1      # PowerShell 7 compatibility profile on Windows
Invoke-Pester deploy/windows/tests/FakeSmtpDeployment.Tests.ps1
$env:FAKESMTP_EXE = 'C:\...\Huherko.FakeSmtp.exe'; Invoke-Pester deploy/windows/tests/FakeSmtpDeployment.Integration.Tests.ps1
```

The files are UTF-8 (no BOM); PowerShell 7 reads them that way by default. The tests also run in pwsh on Linux (without the Windows parts: SCM, firewall, ACL).
