---
title: System requirements
summary: Operating system, runtime, browser, ports and memory.
order: 40
keywords: requirements, windows, linux, .net, powershell, browser, ports, wymagania, przeglądarka
related: install-windows-msi, install-windows-zip, install-docker, install-from-source
---
| Way to install | Needs |
| --- | --- |
| Windows installer (MSI) and Windows zip | Windows 10 1809 or Windows Server 2019 or newer, 64-bit; administrator rights; **PowerShell 7.4** or newer (`pwsh.exe`) |
| Docker image | a Docker host; the image contains the ASP.NET Core 11 runtime |
| Build from source | .NET SDK 11, Node.js 20.19 or newer (26 recommended) and npm |

The Windows packages carry their own .NET 11 runtime, so no .NET installation is needed. Windows PowerShell 5.1 is not supported by the installation scripts.

## Browser

A current version of Chrome, Edge, Firefox or Safari with JavaScript. The automated tests run in Chromium, Firefox and WebKit. [Passkeys](wiki:passkeys) need HTTPS or `localhost`.

## Ports

| Port | Used for | Default |
| --- | --- | --- |
| 5000 | web panel and API | this computer only |
| 25 | SMTP | on, all network addresses |
| 143 | IMAP | on; **off** in the Windows installer |
| 110 | POP3 | on; **off** in the Windows installer |

In Docker the ports inside the container are 8080, 2525, 1143 and 1110. On Linux a program without root rights cannot open ports below 1024: use for example `--smtpport=2525`.

## Memory and disk

There is no fixed minimum. The memory for messages that are being received is limited to one eighth of the available memory, at least 64 MB and at most 512 MB. The database grows with the stored mail; set [retention](wiki:retention) if the server runs for a long time.

## Network

The program works without internet access. This Wiki, the search and the help are part of it. Only these functions connect to other computers: relay, Microsoft Entra ID sign-in and the validation of OAuth2 tokens for SMTP.
