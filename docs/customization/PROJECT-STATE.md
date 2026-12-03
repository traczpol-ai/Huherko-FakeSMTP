# PROJECT-STATE

> Czytaj ten plik na początku każdego zadania. Aktualizuj krótko po każdym zadaniu i ustaw **dokładnie jedno** następne zadanie.

## Repozytorium

- Gałąź robocza: `feature/multi-user-access-control`
- Remote `upstream`: `https://github.com/rnwood/smtp4dev` (gałąź `master`)
- Baza: commit `efbf4b29` (2026-11-21, „chore(deps): update dependency coverlet.collector to 8.0.1 (#2121)”), `git describe` = `3.17.0-ci20261121105-1-gefbf4b29`, ostatnie stabilne wydanie `3.16.1`
- Remote `origin` (własny fork): **nieustawiony** — do dodania przez właściciela
- Stack: .NET 10 (`net10.0`), ASP.NET Core, EF Core 10 + SQLite, Vue 3 + Vite + Element Plus, MailKit/MimeKit 4.15, Serilog, NSwag

## Mapa kodu (skrót dla kolejnych zadań)

| Obszar | Pliki |
|---|---|
| Start, DI, auth, pipeline | `Rnwood.Smtp4dev/Startup.cs`, `Program.cs`, `UserValidationService.cs` |
| Ustawienia | `Server/Settings/ServerOptions.cs`, `RelayOptions.cs`, `UserOptions.cs`, `MailboxOptions.cs`, `appsettings.json`, `Controllers/ServerController.cs` |
| SMTP | `Server/Smtp4devServer.cs`, `Server/MessageConverter.cs`, `Server/MailboxRouter.cs`, `smtpserver/Rnwood.SmtpServer/` |
| IMAP | `Server/ImapServer.cs`, `Server/Imap/SessionHandler.cs`, `Server/Imap/ImapSearchTranslator.cs`, `imapserver/New.LumiSoft.Net/` |
| POP3 | `Server/Pop3/Pop3Server.cs`, `Server/Pop3/CommandHandlers/*.cs` |
| Dane | `Data/Smtp4devDbContext.cs`, `Data/MessagesRepository.cs`, `DbModel/*.cs`, `Migrations/` |
| API | `Controllers/MessagesController.cs`, `SessionsController.cs`, `MailboxesController.cs`, `ServerLogController.cs` |
| Realtime | `Hubs/NotificationsHub.cs` |
| UI | `Rnwood.Smtp4dev/ClientApp/src/components/*.vue`, `router.ts`, `ApiClient/` |
| TLS | `Server/CertificateHelper.cs`, `Server/SSCertGenerator.cs` |
| Windows Service | `WindowsServiceManager.cs`, `Program.cs` (`--install-service`, `--service`) |
| Testy | `Rnwood.Smtp4dev.Tests/` (Controllers, Data, DBMigrations, Server/Pop3, E2E/{Imap,Pop3,WebUI}), `smtpserver/Rnwood.SmtpServer.Tests/`, `imapserver/New.LumiSoft.Net.Tests/`, `Rnwood.Smtp4dev.Desktop.Tests/` (Windows) |

## Status etapów

| Etap | Status |
|---|---|
| 0. Analiza i dokumentacja | ✅ Zakończony (dokumenty w `docs/customization/`) |
| 1. Baseline testów upstream | ⏳ Następny |
| 2–16 | ⬜ Nie rozpoczęte (mapa w `GAP-ANALYSIS.md`) |

## Krytyczne ustalenia bezpieczeństwa (do naprawy w kolejnych etapach)

- POP3 `PASS` akceptuje dowolne hasło (`Server/Pop3/CommandHandlers/PassCommand.cs`).
- `GET /api/server` zwraca hasła użytkowników i `RelayPassword`.
- IMAP `FETCH` pobiera wiadomość po ID bez sprawdzenia mailboxa.
- Web UI/API domyślnie bez logowania (`WebAuthenticationRequired=false`).
- SignalR wysyła zdarzenia do `Clients.All`.
- `NumberOfMessagesToKeep=100` domyślnie kasuje starsze wiadomości.
- `iframe` HTML bez `sandbox`; CSS `url()` może ładować zdalne zasoby.

## Środowisko / baseline

- Etap 0 wykonano bez .NET SDK (analiza statyczna). Build i testy **nie były uruchamiane**.
- Wymagania budowania wg `AGENTS.md`: .NET 10 SDK, Node 20+, npm 10+; Desktop tylko Windows.

## Następne zadanie (dokładnie jedno)

**Etap 1: baseline.** Na maszynie z .NET 10 SDK i Node 20: `dotnet restore`, `dotnet build Rnwood.Smtp4dev/Rnwood.Smtp4dev.csproj`, `dotnet test smtpserver/Rnwood.SmtpServer.Tests -c Release`, `dotnet test Rnwood.Smtp4dev.Tests -c Release --filter "FullyQualifiedName!~E2E"`, `dotnet test imapserver/New.LumiSoft.Net.Tests`, `npm run lint` w `ClientApp`. Zapisać tutaj liczby passed/failed/skipped, czasy i listę znanych niestabilnych testów (IPv6, E2E). Bez zmian w kodzie.
