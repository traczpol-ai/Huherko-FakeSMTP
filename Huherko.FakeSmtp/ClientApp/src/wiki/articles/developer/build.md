---
title: Build
summary: Tools, commands and output for the program, Docker, the MSI and the desktop app.
order: 40
admin: true
keywords: build, compile, sdk, dotnet, npm, msi, docker, kompilacja, budowanie
related: install-from-source, testing, web-client, continuous-integration
---
## Tools

| Tool | Version |
| --- | --- |
| .NET SDK | 11 |
| Node.js | 26, at least 20.19 |
| PowerShell | 7, only for the installer and its tests |
| Windows | only for the MSI and the desktop app |

## Commands

```bash
dotnet build Huherko.FakeSmtp/Huherko.FakeSmtp.csproj     # program and panel
dotnet run --project Huherko.FakeSmtp -- --smtpport=2525 --imapport=1143 --pop3port=1110
dotnet watch run --project Huherko.FakeSmtp               # reload after every change
dotnet publish Huherko.FakeSmtp -c Release -o published
```

`-p:SkipClientApp=true` leaves out the panel if `wwwroot` is already there.

| Product | How |
| --- | --- |
| Docker image | `docker build -f Dockerfile.linux -t huherko-fakesmtp .`, see [Docker](wiki:install-docker) |
| Zip and MSI | workflow `fork - Windows package`; the scripts are in `deploy/windows` |
| Desktop app | `dotnet build Huherko.FakeSmtp.Desktop` on Windows |

## Problems and fixes

| Problem | Fix |
| --- | --- |
| The desktop project fails on Linux | build only the project `Huherko.FakeSmtp` |
| The panel is missing | delete `wwwroot` and build without `SkipClientApp` |
| `npm` reports the wrong version | install the version of the table |
