# Windows deployment (PowerShell 7+)

Full step-by-step instructions: [`deploy/windows/README.md`](../deploy/windows/README.md). Decisions: ADR-032.
Here is a summary and the rules.

## Requirements

- Windows Server 2016+ / Windows 10+, x64.
- **PowerShell 7+ (`pwsh`)**, console as administrator. Windows PowerShell 5.1 is not supported (owner's
  decision); the scripts have `#Requires -Version 7.0` and `#Requires -RunAsAdministrator`.
- No .NET installation is needed: the program is self-contained (ADR-066).
- The package `huherko-fakesmtp-win-x64-<version>.zip` with a `.sha256` checksum, or the MSI installer: [msi-installer.md](msi-installer.md)
  (wizard, silent install, Intune/GPO/SCCM).

## Installation

```powershell
Get-FileHash .\huherko-fakesmtp-win-x64-*.zip -Algorithm SHA256     # compare with .sha256
Expand-Archive .\huherko-fakesmtp-win-x64-*.zip -DestinationPath .\HuherkoFakeSMTP; cd .\HuherkoFakeSMTP
Get-ChildItem -Recurse | Unblock-File
.\install-service.ps1                            # asks for the password without echo
```

Result:

| Item | Value |
|---|---|
| Program | `C:\Program Files\HuherkoFakeSMTP` (Users read-only), scripts in `deploy\` |
| Service | `HuherkoFakeSMTP`, automatic start, restart after failure |
| Service account | virtual `NT SERVICE\HuherkoFakeSMTP` (LocalSystem is rejected) |
| Data | `C:\ProgramData\HuherkoFakeSMTP` (ACL: SYSTEM, Administrators, the service account) |
| First administrator | through `--bootstrap-admin` stdin; the password you type reaches no files, logs or history. Without a password (`-GenerateAdminPassword`, silent MSI) a one-time password goes to `initial-admin-password.txt` in the data directory until the first sign-in |
| Firewall | group `HuherkoFakeSMTP`, one rule per port, only the Huherko FakeSMTP program, `LocalSubnet` by default, Domain/Private profiles; Any is rejected |
| Web panel | `http://127.0.0.1:5000` (no firewall rule) |
| IMAP and POP3 | **off** (owner's decision); turn on with `-EnableImap` / `-EnablePop3` or `-ImapPort` / `-Pop3Port` |

Unattended installation: `-AdminCredential $cred` (for example from SecretManagement), ports: `-SmtpPort`, `-EnableImap`,
`-ImapPort`, `-DisableImap`, `-EnablePop3`, `-Pop3Port`, `-DisablePop3`, `-BindAddress`, `-WebUrls`, firewall: `-FirewallRemoteAddress`,
`-FirewallProfile`.

## After installation

1. Sign in at `http://127.0.0.1:5000` with the administrator account.
2. Create users (Users) and give them rules (Access rules), check "Preview".
3. If IMAP/POP3 clients connect from the network: add an IMAP/POP3 listener with TLS (Listeners), turn off or restrict the
   default one without TLS, then run `update-firewall-rules.ps1`.
4. `verify-installation.ps1`: everything should be PASS (WARN for relay, if it was turned on deliberately).

## Maintenance

| Task | Command |
|---|---|
| Changing listeners/ports | `& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\update-firewall-rules.ps1"` (`-WhatIf` = preview) |
| Check | `& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\verify-installation.ps1"` (exit code 1 on FAIL) |
| Update | `install-service.ps1` from the new package, the same parameters; data and accounts stay |
| Uninstall | `uninstall-service.ps1` removes everything including data (asks for confirmation), `-KeepData` keeps data and the imported certificate |
| Recovering administrator access | PowerShell as administrator: `& "$env:ProgramFiles\HuherkoFakeSMTP\Huherko.FakeSmtp.exe" --reset-admin-password --admin-user admin --baseappdatapath=C:\ProgramData\HuherkoFakeSMTP` (data directory without quotes and without a trailing `\`), password twice (no echo) |
| Backup | stop the service, copy `C:\ProgramData\HuherkoFakeSMTP` (database + settings) |

## Panel from other computers

By default the panel is local only. Remotely: `-WebUrls "https://*:443" -WebHttps` (the panel uses the same TLS certificate as SMTP, see
[tls-certificate.md](tls-certificate.md); `-WebHttpsRedirect` redirects `http://`), or a reverse proxy
with TLS (IIS/ARR, nginx). A remote `http://` sends passwords and the session cookie in clear text; the installer warns about it.

## What has been verified

The scripts passed PSScriptAnalyzer (PowerShell 7 profile on Windows, 0 findings) and the Pester tests in pwsh on Linux,
including an installation run with the real program (fakes only for the SCM, ACLs and the firewall). The CI `smoke` job
in `fork-windows-package.yml` also runs on a real Windows Server: service registration with the virtual account, NTFS ACLs,
firewall rules, `verify-installation.ps1` and `uninstall-service.ps1`. Before the first production deployment go through the
[manual Windows test](windows-manual-test.md) checklist (O6, ADR-043).
