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
| 3b. Bootstrap pierwszego administratora | ✅ Zakończony 2026-12-03 |
| 3c. Logowanie Web (cookie), polityki ról | ✅ Zakończony 2026-12-03 |
| 4. Użytkownicy i role: API + UI admina, `AdminOnly`, sekrety z `/api/server` | ⏳ Następny |
| 5–16 | ⬜ Nie rozpoczęte (mapa w `GAP-ANALYSIS.md`) |

## Krytyczne ustalenia bezpieczeństwa (do naprawy w kolejnych etapach)

- POP3 `PASS` akceptuje dowolne hasło (`Server/Pop3/CommandHandlers/PassCommand.cs`).
- `GET /api/server` zwraca hasła użytkowników i `RelayPassword`.
- IMAP `FETCH` pobiera wiadomość po ID bez sprawdzenia mailboxa.
- ~~Web UI/API domyślnie bez logowania~~ — naprawione w etapie 3c (logowanie zawsze wymagane, ADR-019).
- SignalR wysyła zdarzenia do `Clients.All` (od etapu 3c tylko zalogowanym; podział per użytkownik w etapie 6).
- Każdy zalogowany ma dziś pełny dostęp do API (jedynym kontem jest administrator); `AdminOnly` na endpointach administracyjnych w etapie 4.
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
- Hasher: `Server/Identity/AppPasswordHasher` (`IAppPasswordHasher`), `PasswordHasher<AppUser>` w formacie Identity v3 (PBKDF2). Od etapu 3b zarejestrowany w DI jako singleton. Uwierzytelnianie bez zmian.
- Login normalizowany przez `AppUser.NormalizeUserName` (trim + upper invariant).
- Decyzje właściciela z 2026-12-03 wpisane w `ARCHITECTURE-DECISIONS.md` („Rozstrzygnięte pytania właściciela”, ADR-017).
- Testy: `Rnwood.Smtp4dev.Tests/Identity/` (23: hasher, model na SQLite po migracjach, Down/Up migracji).
- Wynik po etapie 3a: build 0 błędów; `Rnwood.Smtp4dev.Tests` bez E2E 210 / 0 / 1 (z `SMTP4DEV_E2E_ARGS=--disableipv6`, więc `MemoryLeak...QuickCI` też zielony); E2E + MemoryLeak 53 / 0 / 1; `SecurityGaps/` bez zmian, zielone. SmtpServer i lint nieuruchamiane ponownie (bez zmian w tych projektach). Logi: `/mnt/project-files/smtp4dev-etap3a/`.
- Uwaga dla `dotnet ef`: przed `migrations add/remove --no-build` zawsze zbuduj projekt, inaczej narzędzie działa na starym assembly.

## Bootstrap administratora (etap 3b)

Szczegóły i uzasadnienia: ADR-018. Pliki: `DbModel/SystemState.cs`, migracja `20261203231800_AddSystemStateBootstrap`, `Server/Identity/{PasswordPolicy,BootstrapTokenStore,AdminBootstrapService,BootstrapTokenInitializer,AdminBootstrapCli}.cs`, `Controllers/SetupController.cs`, wpięcie w `Startup.cs` (DI + antiforgery), `Program.cs` (tryb CLI), `CommandLineParser.cs`/`CommandLineOptions.cs` (`--bootstrap-admin`, `--admin-user`).

- CLI: `smtp4dev --bootstrap-admin --admin-user <login>`, hasło i potwierdzenie ze stdin (interaktywnie bez echa; w skrypcie dwie linie, np. `printf '%s\n%s\n' "$P" "$P" | smtp4dev --bootstrap-admin --admin-user admin`). Hasło w argumencie jest odrzucane. Kody wyjścia 0/1/2/64.
- Web: `/setup` (pod `BasePath`, jeśli ustawiony). Z tego komputera przez `http://localhost:<port>/setup`; zdalnie trzeba wkleić token z `<katalog danych>/bootstrap-token.txt` (ścieżka jest w logu startowym, sam token nie). Pola: Administrator Login, Password, Confirm Password (+ Bootstrap Token zdalnie).
- Po utworzeniu administratora: `SystemState.BootstrapCompleted = true`, `/setup` zwraca 404 na stałe, token unieważniony i plik skasowany, kolejne uruchomienie CLI kończy się kodem 2.
- Brak domyślnego konta i hasła. Polityka haseł: min. 12 znaków, lista trywialnych, bez loginu w haśle.
- **Granica etapu:** nie ma jeszcze logowania Web UI ani sesji; utworzony administrator nie daje dziś dostępu do niczego, a Web UI/API działają jak upstream (bez logowania przy `WebAuthenticationRequired=false`). Logowanie cookie, `FallbackPolicy` i ochrona SignalR/Swagger to etap 3c. `install-service.ps1` z ADR-004 pkt 1 nie istnieje w repo; instalacja usługi (`--install-service`) bez zmian.
- Testy: `Rnwood.Smtp4dev.Tests/Identity/` +65 (`PasswordPolicyTests`, `BootstrapTokenStoreTests`, `AdminBootstrapServiceTests`, `AdminBootstrapCliTests`, `SetupControllerTests`): zamknięcie po użyciu i trwałość po usunięciu admina, token jednorazowy, odmowa zdalna bez tokenu i ze złym tokenem, reverse proxy i obcy `Host` traktowane jak zdalne, antiforgery, równoległe próby = jeden admin, hasło nigdy w komunikatach.
- Smoke test na prawdziwym procesie (2026-12-03): CLI tworzy admina, drugi raz kod 2, hasło w argumencie odrzucone; web: zdalny POST bez tokenu/ze złym tokenem 403, lokalny przez `X-Forwarded-For` 403, lokalny bez antiforgery 400, zdalny z tokenem 200 i plik tokenu skasowany, potem 404 także po restarcie; plik tokenu `0600`; ani hasło, ani token nie występują w logu.
- Wynik po etapie 3b: build 0 błędów (bez nowych ostrzeżeń w nowych plikach); `Rnwood.Smtp4dev.Tests` bez E2E 275 / 0 / 1 (210 + 65 nowych, z `SMTP4DEV_E2E_ARGS=--disableipv6`); E2E + MemoryLeak 53 / 0 / 1 (bez zmian, bootstrap nie blokuje Web UI); `SecurityGaps/` bez zmian, zielone. SmtpServer i lint nieuruchamiane ponownie (bez zmian w tych projektach i w ClientApp). Logi: `/mnt/project-files/smtp4dev-etap3b/`.

## Logowanie Web (etap 3c)

Szczegóły i uzasadnienia: ADR-019. Pliki: `Server/Identity/{AccountService,AppAuthentication,CookieAntiforgeryFilter}.cs`, `Controllers/AccountController.cs`, wpięcie w `Startup.cs` (cookie, polityki, filtr CSRF, kolejność middleware), `SetupController` (`[IgnoreAntiforgeryToken]`, link do logowania po utworzeniu konta), SPA: `ClientApp/src/{AccountState.ts,ApiClient/AccountController.ts,components/login.vue}`, `router.ts` (guard), `main.ts` (XSRF + 401), `home.vue` (menu „Change password”, „Sign out”).

- Logowanie zawsze wymagane, `WebAuthenticationRequired` ignorowane. Upstreamowy Basic Auth (`ServerOptions.Users`, plaintext) wyłączony dla Web/API.
- Anonimowo tylko: pliki SPA (strona logowania), `GET /api/account/me`, `POST /api/account/login|logout`, `/setup`. API, Swagger (`/api`, `/api/v1/swagger.json`) i hub SignalR bez sesji = 401.
- Cookie `smtp4dev.auth` (`HttpOnly`, `SameSite=Strict`, `Secure` przy HTTPS, 8 h przesuwne); sesja sprawdzana w bazie przy każdym żądaniu (`SecurityStamp`, `IsEnabled`).
- CSRF: nagłówek `X-XSRF-TOKEN` z cookie `XSRF-TOKEN` dla wszystkich POST/PUT/PATCH/DELETE z sesją cookie i dla logowania.
- Blokada: 5 nieudanych prób = 15 min; jeden ogólny komunikat błędu.
- Zmiana własnego hasła (`POST /api/account/change-password`, widok `#/change-password`) i wymuszona zmiana przy `MustChangePassword` (inne API = 403) — zrobione, bo koszt był mały. Ustawianie flagi przez admina w etapie 4.
- Tokeny API: **odłożone** (wymagają też wydawania/unieważniania i UI); kandydat na osobne zadanie po etapie 4.
- E2E: `E2E/E2EAuthHelper.cs` zakłada administratora przez `/setup` (localhost) i loguje Playwright/HttpClient; `E2ETestsWebUIBase` loguje domyślnie (`UITestOptions.SkipLogin` wyłącza), `DarkModeRendering` i `MemoryLeakStressTests` też. Nowe: `E2ETests_WebAuth` (3) i `E2ETests_WebUI_Login` (1).
- `SecurityGaps/`: żaden test nie odwrócony (żadna luka nie jest zamknięta w całości). `SignalRBroadcastsToAllClientsTests` ma dopisek, że luka jest zawężona do zalogowanych i zostaje do etapu 6.
- Testy jednostkowe: `Identity/AccountServiceTests` (logowanie, blokada z zegarem testowym, zmiana hasła), `Identity/WebAuthorizationTests` (polityki, claimy, filtr CSRF, test architektoniczny listy `[AllowAnonymous]`).
- Wynik po etapie 3c: build 0 błędów; `Rnwood.Smtp4dev.Tests` bez E2E 308 / 0 / 1 (275 + 33 nowe); E2E + MemoryLeak 57 / 0 / 1 (53 + 4 nowe); lint 3 errors / 34 warnings (bez zmian); `SecurityGaps/` zielone. SmtpServer nieuruchamiany ponownie (bez zmian). Smoke test na procesie: anonimowo 401 na API/Swagger/negocjacji huba, logowanie bez tokenu 400, złe hasło 401, po zalogowaniu 200, DELETE bez nagłówka 400 i z nagłówkiem 200, po wylogowaniu 401. Logi: `/mnt/project-files/smtp4dev-etap3c/`.
- Uwaga dla wdrożeń: po aktualizacji Web UI i API wymagają konta; bez administratora najpierw `/setup` albo `--bootstrap-admin`. Aplikacja Desktop (WebView) też pokaże stronę logowania.

## Następne zadanie (dokładnie jedno)

**Etap 4: zarządzanie użytkownikami i rolami (API + UI administratora)** zgodnie z mapą w `GAP-ANALYSIS.md` i ADR-019: `api/admin/users` (lista, tworzenie z hasłem tymczasowym i `MustChangePassword=true`, edycja roli, `IsEnabled`, `CanMarkMessagesRead`, `CanDeleteMessages`, reset hasła, odblokowanie; każda zmiana uprawnień zmienia `SecurityStamp`), ochrona przed usunięciem/degradacją ostatniego administratora, `[Authorize(Policy = AdminOnly)]` na endpointach administracyjnych istniejących kontrolerów (ustawienia serwera, relay, import, usuwanie wszystkiego), usunięcie haseł użytkowników i `RelayPassword` z `GET /api/server` (odwrócenie `ServerApiExposesSecretsTests`), widok administracji użytkownikami w SPA i E2E dla dwóch ról. Bez ACL wiadomości (etap 5+).
