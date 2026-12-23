---
title: Project structure
summary: Folders of the source code and what belongs where.
order: 10
admin: true
keywords: source code, repository, folders, architecture, struktura projektu, kod źródłowy, architektura
related: server-components, web-client, build, how-it-works
---
Source code: `https://github.com/traczpol-ai/huherko-fakesmtp`. The project is a fork of smtp4dev (BSD 3-Clause licence).

| Folder | Content |
| --- | --- |
| `Huherko.FakeSmtp` | the program: ASP.NET Core, .NET 11 |
| `Huherko.FakeSmtp/ClientApp` | the web panel: Vue 3, TypeScript, Vite, Element Plus |
| `Huherko.FakeSmtp.Desktop` | window for Windows |
| `Huherko.FakeSmtp.Tests` | unit, integration and browser tests (xUnit) |
| `smtpserver` | SMTP library |
| `imapserver` | IMAP and POP3 library (LumiSoft) |
| `tools/qa` | black-box tests of the running program (pytest) |
| `tools/security`, `tools/stage8`, `tools/audit6`, `tools/audit11` | security tests |
| `tools/diagnostics` | [diagnostics export](wiki:diagnostics-export) |
| `deploy/windows` | PowerShell scripts and the MSI installer |
| `deploy/wazuh` | rules and agent configuration for Wazuh |
| `docs` | notes for developers and operators |
| `docs/customization/ARCHITECTURE-DECISIONS.md` | why something is built the way it is (ADR) |
| `.github/workflows` | [checks and releases](wiki:continuous-integration) |

Inside `Huherko.FakeSmtp`:

| Folder | Content |
| --- | --- |
| `Controllers` | REST endpoints |
| `ApiModel` | objects of the API |
| `Server` | all functions, one folder for each area |
| `Data`, `DbModel`, `Migrations` | database (Entity Framework Core, SQLite) |
| `Hubs` | live updates (SignalR) |
| `Service` | Windows service |
| `TUI` | terminal interface |
| `appsettings.json` | all settings with explanations |
