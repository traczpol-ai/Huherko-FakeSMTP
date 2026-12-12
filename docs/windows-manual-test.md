# Manual installation test on Windows (O6)

A checklist to go through once on a real Windows machine before the first production deployment. The scripts in
`deploy/windows` passed PSScriptAnalyzer and the Pester tests, but some behaviours (SCM, NTFS ACLs, firewall, virtual
account) can only be checked on Windows. Decisions: ADR-032, ADR-043.

**State as of 2026-12-05.** The `smoke` job in `.github/workflows/fork-windows-package.yml` passes on a
real Windows Server 2025 (service installation with the `NT SERVICE\HuherkoFakeSMTP` account, IMAP turned on with
`-EnableImap`, restart, firewall, uninstall). This manual test checks the same on your machine plus the points
CI does not cover (access from the network, the web panel, user permissions, a machine restart).

**Where the package comes from.** The `fork-v1.0.0` release on GitHub (Releases): `huherko-fakesmtp-win-x64-1.0.0.zip` and
`huherko-fakesmtp-win-x64-1.0.0.zip.sha256`. The package contains `app\` (the program), the `*.ps1` scripts,
`FakeSmtpDeployment.psm1`, `README.md` and `LICENSE.md`.

**IMAP and POP3 are off by default** (owner's decision 2026-12-05). You turn them on at installation or
update: `-EnableImap` (port 143), `-EnablePop3` (port 110) or `-ImapPort` / `-Pop3Port`; you turn them off with
`-DisableImap` / `-DisablePop3`. Running `install-service.ps1` again without these parameters does not change the state.

## Environment

- A clean virtual machine: Windows Server 2019 or newer, or Windows 10 1809+ / 11, x64.
- No .NET is needed: since 1.0.5 the package is self-contained. For the check of ADR-066 use a machine with no .NET installed (or with only an older .NET 11 patch).
- PowerShell 7+ (`winget install Microsoft.PowerShell`), console **as administrator**.
- The package `huherko-fakesmtp-win-x64-<version>.zip` and `.sha256` from the `fork-v1.0.0` release (Releases). Test the MSI installer from the same release separately, following `msi-installer.md`.
- A second machine on the same subnet (or the VM host) for network tests; a mail client or `curl`/`openssl`.
- Record the result of every point (OK / error + screenshot or console output). Attach the results to the security
  report (item O6).

## 1. Package

| # | Step | Expected result |
|---|---|---|
| 1.1 | `Get-FileHash .\huherko-fakesmtp-win-x64-*.zip -Algorithm SHA256` | matches `.sha256` |
| 1.2 | `Expand-Archive`, `Get-ChildItem -Recurse \| Unblock-File` | no errors |
| 1.3 | `Test-Path .\LICENSE.md`, `Get-ChildItem .\app\Huherko.FakeSmtp.exe` | `True`, the file exists |
| 1.4 | `.\app\Huherko.FakeSmtp.exe --help` | list of options; without ASP.NET Core Runtime 11 a message about the missing framework |

## 2. Installation

| # | Step | Expected result |
|---|---|---|
| 2.1 | `.\install-service.ps1` (the login is fixed: `admin`; password twice) | `==>` steps without error, a summary at the end |
| 2.2 | `Get-Service HuherkoFakeSMTP \| Format-List *` | `Running`, `StartType Automatic` |
| 2.3 | `sc.exe qc HuherkoFakeSMTP` | `SERVICE_START_NAME : NT SERVICE\HuherkoFakeSMTP`, the path in quotes |
| 2.4 | `sc.exe qfailure HuherkoFakeSMTP` | restart after failure |
| 2.5 | `Get-Acl "$env:ProgramData\HuherkoFakeSMTP" \| Format-List` | only SYSTEM, Administrators, `NT SERVICE\HuherkoFakeSMTP`; no Users/Everyone |
| 2.6 | `Get-Acl "$env:ProgramFiles\HuherkoFakeSMTP"` | Users read-only |
| 2.7 | `Get-NetFirewallRule -Group HuherkoFakeSMTP \| Get-NetFirewallAddressFilter` | one rule (SMTP only), `LocalSubnet`, no `Any` |
| 2.7a | `Get-NetTCPConnection -State Listen \| Where-Object LocalPort -in 25,143,110` | only SMTP (25) is listening; 143 and 110 closed |
| 2.8 | Application event log, source HuherkoFakeSMTP | a start entry, no errors |
| 2.9 | PowerShell history (`Get-History`, `(Get-PSReadLineOption).HistorySavePath`) | the administrator password appears nowhere |

## 3. Installation check

| # | Step | Expected result |
|---|---|---|
| 3.1 | `& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\verify-installation.ps1"` | all PASS (WARN only deliberate), exit code 0 |
| 3.2 | Stop the service, run 3.1 again | FAIL for the service and ports, exit code 1; then `Start-Service HuherkoFakeSMTP` |

## 4. Functions after installation

| # | Step | Expected result |
|---|---|---|
| 4.1 | `http://127.0.0.1:5000`, sign in as `admin` | the panel works; port 5000 is unreachable from the second machine |
| 4.2 | Create user `user1`, rule `RECIPIENT_EMAIL = user1@test.local` | Preview shows 0 messages |
| 4.3 | From the second machine send 2 SMTP mails (to `user1@test.local` and to `other@test.local`, BCC to `hidden@test.local`) | both in the administrator panel |
| 4.4 | Sign in as `user1` | sees 1 message, without the BCC address |
| 4.5 | `.\install-service.ps1 -EnableImap` (an update, no other parameters) | IMAP listens on 143, a second firewall rule, POP3 still off, messages stay |
| 4.5a | The Diagnostics tab as administrator | a warning about IMAP without TLS (O5) |
| 4.6 | IMAP from the second machine as `user1` | sees only their own message |
| 4.7 | Add an IMAP listener with TLS (Listeners), then `update-firewall-rules.ps1 -WhatIf` and without `-WhatIf` | a new firewall rule for the TLS port |
| 4.8 | API token: menu → API tokens → Create, then `curl -H "Authorization: Bearer <token>" http://127.0.0.1:5000/api/messages` | 200; after Revoke 401 |
| 4.9 | Sign out, use the old cookie (developer tools) | 401 (O8) |

## 5. Maintenance

| # | Step | Expected result |
|---|---|---|
| 5.1 | Recovering access: `Huherko.FakeSmtp.exe --reset-admin-password --admin-user admin --baseappdatapath=C:\ProgramData\HuherkoFakeSMTP` with the service stopped | exit code 0, sign-in with the new password, a `user.admin_recovered` entry in Audit |
| 5.2 | Update: `install-service.ps1` from the same (or a newer) package, the same parameters | accounts, rules and messages stay |
| 5.3 | Restart the machine | the service starts by itself, 3.1 = PASS |
| 5.4 | `uninstall-service.ps1 -KeepData` | the service and firewall rules removed, `C:\ProgramData\HuherkoFakeSMTP` and the imported certificate stay |
| 5.5 | `uninstall-service.ps1` (with confirmation) | the data directory, the program directory and the imported certificate removed |

## After the test

If everything is OK, change item O6 in `security-report.md` to "closed" with the date, the Windows version and the
package number. Report every error with the point number, the console output and the event log entries (without passwords).
