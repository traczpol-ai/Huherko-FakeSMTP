---
title: Install on Windows from the zip package
summary: Install the Windows service with the PowerShell scripts, and the maintenance scripts.
order: 30
keywords: zip, powershell, install-service.ps1, script, firewall, instalacja, skrypt, zapora
related: install-windows-msi, update, uninstall, listeners
features: WIN.service_msi
---
The zip package installs the same service as the MSI, with PowerShell scripts instead of the wizard.

## Steps

Open **PowerShell 7 as administrator** and run:

```powershell
Get-FileHash .\huherko-fakesmtp-win-x64-1.2.0.zip -Algorithm SHA256
Expand-Archive .\huherko-fakesmtp-win-x64-1.2.0.zip -DestinationPath .\HuherkoFakeSMTP
cd .\HuherkoFakeSMTP
Get-ChildItem -Recurse | Unblock-File
.\install-service.ps1
```

The script asks for the password of the administrator `admin` without showing it. The result is the same as in [Install with the MSI](wiki:install-windows-msi#what-gets-installed).

## Parameters of the installation script

| Parameter | Meaning |
| --- | --- |
| `-AdminCredential` | administrator password as a credential object, for unattended installation |
| `-GenerateAdminPassword` | asks nothing and creates `admin` with a [one-time password](wiki:first-start#one-time-password); this also happens when nobody can be asked |
| `-SmtpPort` | SMTP port |
| `-EnableImap`, `-ImapPort`, `-DisableImap` | IMAP, off by default |
| `-EnablePop3`, `-Pop3Port`, `-DisablePop3` | POP3, off by default |
| `-BindAddress` | listen address of the mail servers |
| `-WebUrls` | panel addresses |
| `-FirewallRemoteAddress`, `-FirewallProfile` | who may connect; `Any` is refused |
| `-TlsCertificatePath`, `-TlsMode` | PFX file and SMTP TLS mode |
| `-WebHttps`, `-WebHttpsRedirect` | HTTPS for the panel and the redirect |
| `-InstallDir`, `-DataDir` | directories |

## Maintenance scripts

They are in the folder `deploy` of the program directory.

| Task | Script |
| --- | --- |
| adjust the firewall after a change of ports or [listeners](wiki:listeners) | `update-firewall-rules.ps1`, with `-WhatIf` for a preview |
| check the installation | `verify-installation.ps1`, exit code 1 on a FAIL |
| update | `install-service.ps1` from the new package |
| uninstall | `uninstall-service.ps1`, see [Uninstall](wiki:uninstall) |

## The program as a service without the scripts

`Huherko.FakeSmtp --install-service` registers the Windows service only, and `--uninstall-service` removes it. They do not create firewall rules, permissions or an administrator. Use the scripts for a real installation.
