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
| 1. Baseline testów upstream | ✅ Zakończony 2026-12-03 (`BASELINE.md`) |
| 2. Testy charakteryzujące luki bezpieczeństwa | ✅ Zakończony 2026-12-03 (`Rnwood.Smtp4dev.Tests/SecurityGaps/`) |
| 3a. Encje `AppUser`/`Role`, migracja, hasher | ✅ Zakończony 2026-12-03 |
| 3b. Bootstrap pierwszego administratora | ⏳ Następny |
| 3c–16 | ⬜ Nie rozpoczęte (mapa w `GAP-ANALYSIS.md`) |

## Krytyczne ustalenia bezpieczeństwa (do naprawy w kolejnych etapach)

- POP3 `PASS` akceptuje dowolne hasło (`Server/Pop3/CommandHandlers/PassCommand.cs`).
- `GET /api/server` zwraca hasła użytkowników i `RelayPassword`.
- IMAP `FETCH` pobiera wiadomość po ID bez sprawdzenia mailboxa.
- Web UI/API domyślnie bez logowania (`WebAuthenticationRequired=false`).
- SignalR wysyła zdarzenia do `Clients.All`.
- `NumberOfMessagesToKeep=100` domyślnie kasuje starsze wiadomości.
- `iframe` HTML bez `sandbox`; CSS `url()` może ładować zdalne zasoby.

## Środowisko / baseline

Szczegóły i polecenia: `BASELINE.md`. Skrót (SDK 10.0.115, Node 22.23.5, kod = upstream `efbf4b29`):

- Build: OK, 0 błędów, 28 ostrzeżeń.
- `Rnwood.SmtpServer.Tests`: 231 passed / 6 failed / 1 skipped. 6 czerwonych to testy IPv6 i połączeń zdalnych (`ServerTests.Start_CanConnect`, `Start_CanNotConnect`), środowiskowe.
- `Rnwood.Smtp4dev.Tests` bez E2E: 174 / 1 / 1. Czerwony `MemoryLeakStressTests...QuickCI` tylko bez `--disableipv6`.
- `Rnwood.Smtp4dev.Tests` E2E + MemoryLeak (z `SMTP4DEV_E2E_ARGS=--disableipv6`): 53 / 0 / 1.
- LumiSoft (`netcoreapp3.1`) i Desktop (Windows): nieuruchamiane.
- `npm run lint`: 3 errors / 34 warnings (stan upstream).
- Reguła: każdy etap musi zostawić te liczby bez nowych czerwonych testów i bez nowych błędów lint.

## Testy charakteryzujące luki (etap 2)

Katalog `Rnwood.Smtp4dev.Tests/SecurityGaps/`. Każda klasa ma `[Trait("Category", "SecurityGapCharacterization")]`, `[Trait("ExpectedToChangeIn", "...")]` i `[Trait("GapRequirement", "...")]`, a każdy test ma prefiks `SecurityGap_`. Testy **przechodzą dziś celowo**, bo opisują obecne, niebezpieczne zachowanie. Uruchomienie: `dotnet test Rnwood.Smtp4dev.Tests --filter "Category=SecurityGapCharacterization"`.

**Zasada odwracania:** etap, który naprawia lukę, odwraca asercje w danym teście (komentarz `DOCELOWO:` przy każdej asercji mówi jak), zmienia nazwę na opis docelowego zachowania i `Category` na `SecurityGapFixed`. Test, który zaczyna padać bez świadomej naprawy, oznacza zmianę zachowania do wyjaśnienia.

| Klasa | Luka | Odwrócić w |
|---|---|---|
| `Pop3PassAcceptsAnyPasswordTests` (3) | POP3 `PASS` przyjmuje złe hasło i nieznanego użytkownika; po złym haśle `RETR` czyta mailbox ofiary | Etap 9 |
| `ImapFetchIgnoresMailboxTests` (1) | `Session_Fetch` zwraca wiadomość z cudzego mailboxa po samym ID (`GetAllMessages()`); test woła prywatny handler przez refleksję, bo klient IMAP nie poda GUID-a | Etap 8 |
| `ServerApiExposesSecretsTests` (3) | `GetServer()` zwraca `Users[].Password` i `RelayPassword`, także w zserializowanym JSON | Etap 4 |
| `SignalRBroadcastsToAllClientsTests` (3) | `NotificationsHub` wysyła `messageschanged`/`folderschanged` (z nazwą mailboxa) i `sessionupdated` do `Clients.All` | Etap 3c/6 |
| `HtmlIframeWithoutSandboxTests` (2) | `<iframe>` w `messageviewhtml.vue` i `messagepartpreview.vue` bez `sandbox` (test statyczny na plikach `.vue`) | Nieprzypisany w mapie (wym. 30) |

Wynik po etapie 2 (2026-12-03, kod aplikacji bez zmian): nowe testy 12/12 zielone; `Rnwood.Smtp4dev.Tests` bez E2E 186 / 1 / 1 (baseline 174 + 12 nowych, ten sam środowiskowy czerwony `MemoryLeak...QuickCI`); E2E + MemoryLeak z `--disableipv6` 53 / 0 / 1; lint 3 errors / 34 warnings (bez zmian). `Rnwood.SmtpServer.Tests` nieuruchamiane ponownie (projekt i jego zależności bez zmian).

## Model użytkowników (etap 3a)

- Encje: `DbModel/AppUser.cs`, `DbModel/Role.cs`, `DbModel/ApiToken.cs`; konfiguracja EF w `Data/IdentityModelConfiguration.cs` (w `Smtp4devDbContext` jedna linia wpięcia + `DbSet`: `AppUsers`, `Roles`, `ApiTokens`).
- Migracja `20261203230243_AddAppUsersAndRoles`: tabele `Roles` (seed `1 Administrator`, `2 User`), `AppUsers` (unikalny `NormalizedUserName`, FK do roli `RESTRICT`), `ApiTokens` (unikalny `TokenHash`, kaskada z użytkownikiem). Upstream nie ma tych tabel, więc brak kolizji schematu.
- Uprawnienia nadawane przez admina: `AppUser.CanMarkMessagesRead`, `AppUser.CanDeleteMessages` (domyślnie `false`). Egzekwowanie w etapach ACL.
- Hasher: `Server/Identity/AppPasswordHasher` (`IAppPasswordHasher`), `PasswordHasher<AppUser>` w formacie Identity v3 (PBKDF2). **Nie jest jeszcze zarejestrowany w DI** (zrobi to etap 3b). Uwierzytelnianie bez zmian.
- Login normalizowany przez `AppUser.NormalizeUserName` (trim + upper invariant).
- Decyzje właściciela z 2026-12-03 wpisane w `ARCHITECTURE-DECISIONS.md` („Rozstrzygnięte pytania właściciela”, ADR-017).
- Testy: `Rnwood.Smtp4dev.Tests/Identity/` (23: hasher, model na SQLite po migracjach, Down/Up migracji).
- Wynik po etapie 3a: build 0 błędów; `Rnwood.Smtp4dev.Tests` bez E2E 210 / 0 / 1 (z `SMTP4DEV_E2E_ARGS=--disableipv6`, więc `MemoryLeak...QuickCI` też zielony); E2E + MemoryLeak 53 / 0 / 1; `SecurityGaps/` bez zmian, zielone. SmtpServer i lint nieuruchamiane ponownie (bez zmian w tych projektach). Logi: `/mnt/project-files/smtp4dev-etap3a/`.
- Uwaga dla `dotnet ef`: przed `migrations add/remove --no-build` zawsze zbuduj projekt, inaczej narzędzie działa na starym assembly.

## Następne zadanie (dokładnie jedno)

**Etap 3b: bootstrap pierwszego administratora** zgodnie z ADR-004: CLI `--bootstrap-admin --admin-user <login>` z hasłem ze stdin, web `/setup` tylko bez admina i z loopback lub jednorazowym tokenem, trwałe zamknięcie bootstrapu (`SystemState.BootstrapCompleted`), polityka haseł (min. 12 znaków, lista trywialnych), rejestracja `IAppPasswordHasher` w DI. Bez logowania cookie i bez zmian w autoryzacji API (to etap 3c).
