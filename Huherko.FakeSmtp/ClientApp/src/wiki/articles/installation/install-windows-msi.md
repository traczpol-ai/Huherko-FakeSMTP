---
title: Install on Windows with the MSI
summary: The installation wizard page by page, silent installation and what gets installed.
order: 10
keywords: msi, installer, wizard, silent, intune, gpo, sccm, service, instalacja, instalator, kreator
related: msi-reference, first-start, update, uninstall, tls-certificate
features: WIN.service_msi
---
The MSI is the recommended way on Windows. It installs a Windows service, creates firewall rules and the first administrator.

## Before you start

- Read the [system requirements](wiki:system-requirements). PowerShell 7.4 or newer has to be installed first.
- Download `HuherkoFakeSMTP-<version>-x64.msi` and its `.sha256` file, and compare the checksum:

```powershell
Get-FileHash .\HuherkoFakeSMTP-1.2.0-x64.msi -Algorithm SHA256
```

## Wizard

1. **Welcome.** On an upgrade the wizard shows only the requirements and "Ready to upgrade".
2. **Required components.** A list with OK or MISSING: Windows version, administrator rights, PowerShell, free ports, no foreign service of the same name. **Next** stays blocked while something is missing; **Check again** repeats the test.
3. **Licence.** The BSD 3-Clause licence of smtp4dev.
4. **Installation directory.**
5. **Protocols and ports.** The SMTP port, and IMAP and POP3, which are off until you tick them.
6. **Network and firewall.** Listen address (empty = all), web panel address (empty = `http://127.0.0.1:5000`) and the remote addresses that the firewall allows (default `LocalSubnet`).
7. **TLS certificate** (optional). A PFX file, its password and the SMTP TLS mode. The file is checked at once.
8. **Administrator.** The login is always `admin`; type the password twice. This page cannot be skipped. An administrator in kept data of an earlier installation stays unchanged.
9. **Summary**, installation and the last page with the panel address.

Each **Next** checks the values and lists the problems.

## What gets installed

| Item | Value |
| --- | --- |
| Program | `C:\Program Files\HuherkoFakeSMTP` |
| Service | `HuherkoFakeSMTP`, automatic start, restart after a failure |
| Service account | virtual account `NT SERVICE\HuherkoFakeSMTP`; LocalSystem is refused |
| Data | `C:\ProgramData\HuherkoFakeSMTP` |
| Web panel | `http://127.0.0.1:5000`, this computer only |
| SMTP | port 25 |
| IMAP, POP3 | off |
| Firewall | group `HuherkoFakeSMTP`: one rule for each port, only for this program, remote addresses `LocalSubnet`, profiles Domain and Private |

With a PFX file at the first installation, HTTPS for the panel on port 443 and the redirect from `http` are switched on as well.

## Silent installation

```powershell
msiexec /i HuherkoFakeSMTP-1.2.0-x64.msi /qn /norestart /l*v "$env:TEMP\HuherkoFakeSMTP-install.log" ADMIN_PASSWORD="<password>" SMTP_PORT=25 FIREWALL_REMOTE_ADDRESSES=10.0.0.0/8
```

All properties and exit codes are in the [MSI reference](wiki:msi-reference). A wrong value ends the installation with code 1603 and `FAKESMTP-25010` before anything changes.

Without `ADMIN_PASSWORD` the first installation creates the account `admin` with a [one-time password](wiki:first-start#one-time-password) in a protected file on the computer.

> [!WARNING]
> A distribution tool such as Intune may store the command line with the password. Leave `ADMIN_PASSWORD` out and use the one-time password, or give a temporary password and change it after the first sign-in.

## Check the result

1. Open `http://127.0.0.1:5000` on the server and sign in as `admin`.
2. Run the verification script in PowerShell 7 as administrator. Every line should say PASS.

```powershell
& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\verify-installation.ps1"
```

## Problems and fixes

| Problem | Fix |
| --- | --- |
| **Next** is blocked on "Required components" | install what is marked MISSING, usually PowerShell 7.4, and press **Check again** |
| Code 1603 | look for `FAKESMTP-250` in the log or in the Application event log and use the [error list](wiki:msi-reference#error-codes) |
| Port 25 is taken | stop the other mail service, choose another `SMTP_PORT`, or skip the check with `SKIP_PORT_CHECK=1` |
| Other computers cannot connect | allow their network with `FIREWALL_REMOTE_ADDRESSES`; `Any` is refused on purpose |
