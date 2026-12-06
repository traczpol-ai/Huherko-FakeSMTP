# PROJECT-STATE

> Czytaj ten plik na początku każdego zadania. Aktualizuj krótko po każdym zadaniu i ustaw **dokładnie jedno** następne zadanie.

## Repozytorium

- Gałąź robocza: `feature/multi-user-access-control`
- Remote `upstream`: `https://github.com/rnwood/smtp4dev` (gałąź `master`)
- Baza: commit `efbf4b29` (2026-11-21, „chore(deps): update dependency coverlet.collector to 8.0.1 (#2121)”), `git describe` = `3.17.0-ci20261121105-1-gefbf4b29`, ostatnie stabilne wydanie `3.16.1`
- Remote `origin` (własny fork): **nieustawiony** — do dodania przez właściciela
- Stack: .NET 10 (`net10.0`), ASP.NET Core, EF Core 10 + SQLite, Vue 3 + Vite + Element Plus, MailKit/MimeKit 4.18 (od O4), Serilog, NSwag

## Mapa kodu (skrót dla kolejnych zadań)

| Obszar | Pliki |
|---|---|
| Start, DI, auth, pipeline | `Huherko.FakeSmtp/Startup.cs`, `Program.cs`, `UserValidationService.cs` |
| Ustawienia | `Server/Settings/ServerOptions.cs`, `RelayOptions.cs`, `UserOptions.cs`, `MailboxOptions.cs`, `appsettings.json`, `Controllers/ServerController.cs` |
| SMTP | `Server/FakeSmtpServer.cs`, `Server/MessageConverter.cs`, `Server/MailboxRouter.cs`, `smtpserver/Rnwood.SmtpServer/` |
| Listenery | `Server/Listeners/ListenerManager.cs` (transakcje, stan), `ListenerValidator.cs`, `ListenerAddress.cs` (konflikty), `DefaultListeners.cs` (domyślne z `ServerOptions`), `ListenerStore.cs`, `Controllers/AdminListenersController.cs`, ClientApp `listeneradmin.vue`, `ApiClient/ListenersController.ts`; hosty: `FakeSmtpServer`, `ImapServer`, `Pop3Server` |
| IMAP/POP3 wspólne | `Server/MailAccess/MailAccess.cs` (logowanie kontem z bazy, widok ACL sesji: `MailIdentity`, `MailView`, `MailAccessResolver`, `MailAuthenticator`) |
| IMAP | `Server/ImapServer.cs`, `Server/Imap/SessionHandler.cs`, `Server/Imap/ImapSearchTranslator.cs`, `imapserver/New.LumiSoft.Net/` |
| POP3 | `Server/Pop3/Pop3Server.cs`, `Server/Pop3/Pop3Access.cs` (maildrop, widok per polecenie), `Server/Pop3/Pop3Security.cs`, `Server/Pop3/CommandHandlers/*.cs` |
| Dane | `Data/FakeSmtpDbContext.cs`, `Data/MessagesRepository.cs`, `DbModel/*.cs`, `Migrations/` |
| API | `Controllers/MessagesController.cs`, `SessionsController.cs`, `MailboxesController.cs`, `ServerLogController.cs`, `AdminUsersController.cs`, `AdminAccessRulesController.cs`, `AdminListenersController.cs` |
| Relay | `Server/Settings/RelayOptions.cs` (`Enabled`, `IsExternalDeliveryAllowed`), `Server/Relay/ExternalDeliveryDisabledException.cs`, `FakeSmtpServer.TryRelayMessage`/`Send` |
| HTML wiadomości | `Server/Html/MessageHtmlSanitizer.cs` (sanitizacja, cid → data:), `Server/Html/ContentSecurityHeaders.cs` (CSP, nosniff, typy inline), `MessagesController.GetMessageHtml`/`GetPartContent`, ClientApp `messageviewhtml.vue`, `messagepartpreview.vue` |
| ACL | `Server/Acl/MessageAccessService.cs` (zakres), `RecipientVisibility.cs` (ukrywanie odbiorców koperty, O1), `AccessRuleValueNormalizer.cs`, `AccessRuleAdministrationService.cs` (API reguł, podgląd), `AclAddressNormalizer.cs` |
| Realtime | `Hubs/NotificationsHub.cs` (endpoint), `Hubs/NotificationsSender.cs` (wysyłka per użytkownik), `Hubs/ConnectedUsersRegistry.cs` |
| Wyszukiwanie | `Server/Search/MessageSearchQuery.cs` (kryteria → predykat SQL), `Server/Search/InvalidSearchQueryException.cs` (400) |
| Audyt | `Server/Audit/` (`AuditEntry.cs` akcje i szczegóły bez sekretów, `AuditLog.cs` zapis, `AuditQuery.cs` odczyt/CSV, `SettingsAuditDiff.cs`, `MessageAudit.cs`), `DbModel/AuditEvent.cs`, `Data/AuditModelConfiguration.cs`, `Controllers/AdminAuditController.cs`, ClientApp `auditlog.vue` |
| Retencja, diagnostyka | `Server/Retention/Retention.cs` (`RetentionRunner`, zadanie w tle), `FakeSmtpServer.TrimMessages`, `Server/Diagnostics/DiagnosticsService.cs`, `Controllers/AdminDiagnosticsController.cs`, ClientApp `diagnostics.vue`, zakładka Retention w `settingsdialog.vue` |
| UI | `Huherko.FakeSmtp/ClientApp/src/components/*.vue`, `router.ts`, `ApiClient/` |
| TLS | `Server/CertificateHelper.cs`, `Server/SSCertGenerator.cs` |
| Windows Service | `WindowsServiceManager.cs`, `Program.cs` (`--install-service`, `--service`, `--deployment-info`), `Server/Deployment/DeploymentInfo.cs`, `deploy/windows/` (skrypty, moduł, testy Pester), `.github/workflows/fork-windows-package.yml` |
| Testy | `Huherko.FakeSmtp.Tests/` (Controllers, Data, DBMigrations, Server/Pop3, E2E/{Imap,Pop3,WebUI}), `smtpserver/Rnwood.SmtpServer.Tests/`, `imapserver/New.LumiSoft.Net.Tests/`, `Huherko.FakeSmtp.Desktop.Tests/` (Windows) |

## Status etapów

| Etap | Status |
|---|---|
| 0. Analiza i dokumentacja | ✅ Zakończony (dokumenty w `docs/customization/`) |
| 1. Baseline testów upstream | ✅ Zakończony 2026-12-03 (`BASELINE.md`) |
| 2. Testy charakteryzujące luki bezpieczeństwa | ✅ Zakończony 2026-12-03 (`Huherko.FakeSmtp.Tests/SecurityGaps/`) |
| 3a. Encje `AppUser`/`Role`, migracja, hasher | ✅ Zakończony 2026-12-03 |
| 3b. Bootstrap pierwszego administratora | ✅ Zakończony 2026-12-03 |
| 3c. Logowanie Web (cookie), polityki ról | ✅ Zakończony 2026-12-03 |
| 4. Użytkownicy i role: API + UI admina, `AdminOnly`, sekrety z `/api/server` | ✅ Zakończony 2026-12-04 |
| 5a. Denormalizacja pól wiadomości pod ACL (`EnvelopeFrom`, domeny, `MessageRecipient`, backfill) | ✅ Zakończony 2026-12-04 |
| 5b. `LocalEndPoint` w sesji biblioteki SMTP | ✅ Zrobiony razem z 5a 2026-12-04 |
| 5c. Reguły ACL (`AccessRuleGroup`/`AccessRule`) i `MessageAccessService` | ✅ Zakończony 2026-12-04 |
| 6. Wpięcie ACL w kontrolery wiadomości/mailboxów/sesji i SignalR | ✅ Zakończony 2026-12-04 |
| 7. Wyszukiwanie z ACL (basic/advanced), liczniki | ✅ Zakończony 2026-12-04 |
| 8. IMAP: login z bazy, widok wg ACL, FETCH/SEARCH przez zakres | ✅ Zakończony 2026-12-04 |
| 9. POP3: realny PASS, ACL, usuwanie | ✅ Zakończony 2026-12-04 |
| 10a. API i UI reguł dostępu (ACL) | ✅ Zakończony 2026-12-04 |
| 10b. Panel ustawień serwera, ograniczenie relay/compose, bezpieczne domyślne (50 MB, Web 127.0.0.1) | ✅ Zakończony 2026-12-04 |
| 10c. Bezpieczne renderowanie HTML (ADR-011) | ✅ Zakończony 2026-12-04 |
| 11a. Listenery SMTP: model, walidacja, `ListenerManager` z rollbackiem, API admina | ✅ Zakończony 2026-12-04 |
| 11b. Listenery IMAP/POP3 przez `ListenerManager`, UI listenerów | ✅ Zakończony 2026-12-04 |
| 12. Skrypty PowerShell, firewall, bootstrap w instalatorze (`deploy/windows/`), paczka win-x64 z CI | ✅ Zakończony 2026-12-04 (skrypty Windows bez uruchomienia na Windows, patrz niżej) |
| 13. Windows Certificate Store / TLS w panelu | ⏭️ Pominięty (decyzja właściciela 2026-12-04) |
| 14. Dziennik audytu w bazie, retencja, diagnostyka | ✅ Zakończony 2026-12-04 |
| 15. Pełna regresja + dokumentacja | ✅ Zakończony 2026-12-04 (`docs/pl/`, ADR-035) |
| 16. Branding (tylko UI/teksty) | ⏳ Następny, czeka na zgodę właściciela |

## Krytyczne ustalenia bezpieczeństwa (do naprawy w kolejnych etapach)

- ~~POP3 `PASS` akceptuje dowolne hasło~~ — naprawione w etapie 9 (ADR-026): POP3 loguje kontami z bazy, User widzi tylko zakres ACL, DELE domyślnie wyłączone.
- POP3 bez `Pop3TlsMode` i IMAP (bez TLS do etapu 11) przesyłają hasło konta otwartym tekstem; dla POP3 zalecane TLS + `Pop3SecureConnectionRequired=true` (od etapu 9 działa).
- ~~`GET /api/server` zwraca hasła użytkowników i `RelayPassword`~~ — naprawione w etapie 4 (ADR-020).
- ~~IMAP `FETCH` pobiera wiadomość po ID bez sprawdzenia mailboxa~~ — naprawione w etapie 8 (ADR-025): IMAP loguje kontami z bazy, User widzi tylko zakres ACL, FETCH sprawdza każde ID w widoku sesji.
- IMAP nie ma TLS, więc `LOGIN` z hasłem konta idzie otwartym tekstem (ADR-025); do etapu 11 (listenery z TLS) tylko w zaufanej sieci.
- ~~Web UI/API domyślnie bez logowania~~ — naprawione w etapie 3c (logowanie zawsze wymagane, ADR-019).
- ~~SignalR wysyła zdarzenia mailboxów do `Clients.All`~~ — naprawione w etapie 6 (ADR-023): zdarzenia wiadomości tylko do użytkowników z wiadomością w zakresie, hub bez metod wywoływalnych przez klienta.
- ~~Brak ACL wiadomości w Web/API~~ — naprawione w etapie 6 (ADR-023): lista, `{id}`, RAW/EML, części, mailboxy, foldery, oznaczanie i usuwanie tylko w zakresie; cudza wiadomość = 404. IMAP z ACL od etapu 8, POP3 od etapu 9.
- Kolumna To listy i widok wiadomości pokazują wszystkich odbiorców z koperty (także dostarczonych do innych mailboxów, np. BCC); User z regułą `RECIPIENT_EMAIL` widzi innych adresatów tej samej transakcji SMTP (znalezione w etapie 7, ADR-024; wym. 29). **Nadal otwarte**, od etapu 15 opisane testem `SecurityGaps/EnvelopeRecipientsVisibleToUserTests`; propozycja O1 w `docs/pl/raport-bezpieczenstwa.md`.
- Otwarte po etapie 15 (propozycje O2–O8 w `docs/pl/raport-bezpieczenstwa.md`, niezaimplementowane bez zgody właściciela): tokeny API (decyzja nr 4, jest tylko encja `ApiToken`), SMTP AUTH z `ServerOptions.Users` (hasła jawnym tekstem), podatne zależności upstream (AngleSharp 1.4.0, MailKit 4.15.1, System.Security.Cryptography.Pkcs 10.0.0), domyślny IMAP/POP3 bez TLS, brak weryfikacji skryptów na prawdziwym Windows, brak odzyskania dostępu po utracie administratorów, wylogowanie nie unieważnia cookie po stronie serwera.
- ~~`NumberOfMessagesToKeep=100` domyślnie kasuje starsze wiadomości~~ — naprawione w etapie 14 (ADR-034): domyślnie 0 = bez limitu, retencja wg wieku/rozmiaru jawnie w ustawieniach i audytowana.
- ~~`iframe` HTML bez `sandbox`; CSS `url()` może ładować zdalne zasoby~~ — naprawione w etapie 10c (ADR-029): sandbox bez skryptów, CSP, sanitizacja na serwerze, wyłączenie tylko dla Administratora.

## Środowisko / baseline

Szczegóły i polecenia: `BASELINE.md`. Skrót (SDK 10.0.115, Node 22.23.5, kod = upstream `efbf4b29`):

- Build: OK, 0 błędów, 28 ostrzeżeń.
- `Rnwood.SmtpServer.Tests`: 231 passed / 6 failed / 1 skipped. 6 czerwonych to testy IPv6 i połączeń zdalnych (`ServerTests.Start_CanConnect`, `Start_CanNotConnect`), środowiskowe.
- `Huherko.FakeSmtp.Tests` bez E2E: 174 / 1 / 1. Czerwony `MemoryLeakStressTests...QuickCI` tylko bez `--disableipv6`.
- `Huherko.FakeSmtp.Tests` E2E + MemoryLeak (z `FAKESMTP_E2E_ARGS=--disableipv6`): 53 / 0 / 1.
- LumiSoft (`netcoreapp3.1`) i Desktop (Windows): nieuruchamiane.
- `npm run lint`: 3 errors / 34 warnings (stan upstream).
- Reguła: każdy etap musi zostawić te liczby bez nowych czerwonych testów i bez nowych błędów lint.

## Testy charakteryzujące luki (etap 2)

Katalog `Huherko.FakeSmtp.Tests/SecurityGaps/`. Każda klasa ma `[Trait("Category", "SecurityGapCharacterization")]`, `[Trait("ExpectedToChangeIn", "...")]` i `[Trait("GapRequirement", "...")]`, a każdy test ma prefiks `SecurityGap_`. Testy **przechodzą dziś celowo**, bo opisują obecne, niebezpieczne zachowanie. Uruchomienie: `dotnet test Huherko.FakeSmtp.Tests --filter "Category=SecurityGapCharacterization"`.

**Zasada odwracania:** etap, który naprawia lukę, odwraca asercje w danym teście (komentarz `DOCELOWO:` przy każdej asercji mówi jak), zmienia nazwę na opis docelowego zachowania i `Category` na `SecurityGapFixed`. Test, który zaczyna padać bez świadomej naprawy, oznacza zmianę zachowania do wyjaśnienia.

| Klasa | Luka | Odwrócić w |
|---|---|---|
| `Pop3PassAcceptsAnyPasswordTests` (3 → 4, `SecurityGapFixed`) | POP3 `PASS` przyjmował złe hasło i nieznanego użytkownika; po złym haśle `RETR` czytał mailbox ofiary; teraz test na prawdziwym serwerze POP3 w procesie (także hasło z `ServerOptions.Users` odrzucone) | ✅ Odwrócony w etapie 9 |
| `ImapFetchIgnoresMailboxTests` (1 → 3, `SecurityGapFixed`) | `Session_Fetch` zwracał wiadomość z cudzego mailboxa po samym ID (`GetAllMessages()`), także sesji bez logowania; test woła prywatny handler przez refleksję, bo klient IMAP nie poda GUID-a | ✅ Odwrócony w etapie 8 |
| ~~`ServerApiExposesSecretsTests` (3)~~ → `ServerApiHidesSecretsTests` (12, `SecurityGapFixed`) | `GetServer()` zwracał `Users[].Password` i `RelayPassword` | ✅ Odwrócony w etapie 4 |
| ~~`SignalRBroadcastsToAllClientsTests` (2)~~ → `SignalRPerUserMessageEventsTests` (7, `SecurityGapFixed`); sesje/log w `SignalRAdministrativeEventsTests` (etap 4) | `NotificationsHub` wysyłał `messageschanged`/`folderschanged` (z nazwą mailboxa) do `Clients.All`, a jego publiczne metody wysyłające mógł wywołać każdy klient | ✅ Odwrócony w etapie 6 |
| `HtmlIframeWithoutSandboxTests` (2 → 4, `SecurityGapFixed`) | `<iframe>` w `messageviewhtml.vue` i `messagepartpreview.vue` bez `sandbox` (test statyczny na plikach `.vue`); teraz sandbox bez `allow-scripts`/`allow-same-origin`, wyjątek tylko podgląd PDF, brak `contentDocument` | ✅ Odwrócony w etapie 10c |

Wynik po etapie 2 (2026-12-03, kod aplikacji bez zmian): nowe testy 12/12 zielone; `Huherko.FakeSmtp.Tests` bez E2E 186 / 1 / 1 (baseline 174 + 12 nowych, ten sam środowiskowy czerwony `MemoryLeak...QuickCI`); E2E + MemoryLeak z `--disableipv6` 53 / 0 / 1; lint 3 errors / 34 warnings (bez zmian). `Rnwood.SmtpServer.Tests` nieuruchamiane ponownie (projekt i jego zależności bez zmian).

## Model użytkowników (etap 3a)

- Encje: `DbModel/AppUser.cs`, `DbModel/Role.cs`, `DbModel/ApiToken.cs`; konfiguracja EF w `Data/IdentityModelConfiguration.cs` (w `FakeSmtpDbContext` jedna linia wpięcia + `DbSet`: `AppUsers`, `Roles`, `ApiTokens`).
- Migracja `20261203230243_AddAppUsersAndRoles`: tabele `Roles` (seed `1 Administrator`, `2 User`), `AppUsers` (unikalny `NormalizedUserName`, FK do roli `RESTRICT`), `ApiTokens` (unikalny `TokenHash`, kaskada z użytkownikiem). Upstream nie ma tych tabel, więc brak kolizji schematu.
- Uprawnienia nadawane przez admina: `AppUser.CanMarkMessagesRead`, `AppUser.CanDeleteMessages` (domyślnie `false`). Egzekwowanie w etapach ACL.
- Hasher: `Server/Identity/AppPasswordHasher` (`IAppPasswordHasher`), `PasswordHasher<AppUser>` w formacie Identity v3 (PBKDF2). Od etapu 3b zarejestrowany w DI jako singleton. Uwierzytelnianie bez zmian.
- Login normalizowany przez `AppUser.NormalizeUserName` (trim + upper invariant).
- Decyzje właściciela z 2026-12-03 wpisane w `ARCHITECTURE-DECISIONS.md` („Rozstrzygnięte pytania właściciela”, ADR-017).
- Testy: `Huherko.FakeSmtp.Tests/Identity/` (23: hasher, model na SQLite po migracjach, Down/Up migracji).
- Wynik po etapie 3a: build 0 błędów; `Huherko.FakeSmtp.Tests` bez E2E 210 / 0 / 1 (z `FAKESMTP_E2E_ARGS=--disableipv6`, więc `MemoryLeak...QuickCI` też zielony); E2E + MemoryLeak 53 / 0 / 1; `SecurityGaps/` bez zmian, zielone. SmtpServer i lint nieuruchamiane ponownie (bez zmian w tych projektach). Logi: `/mnt/project-files/smtp4dev-etap3a/`.
- Uwaga dla `dotnet ef`: przed `migrations add/remove --no-build` zawsze zbuduj projekt, inaczej narzędzie działa na starym assembly.

## Bootstrap administratora (etap 3b)

Szczegóły i uzasadnienia: ADR-018. Pliki: `DbModel/SystemState.cs`, migracja `20261203231800_AddSystemStateBootstrap`, `Server/Identity/{PasswordPolicy,BootstrapTokenStore,AdminBootstrapService,BootstrapTokenInitializer,AdminBootstrapCli}.cs`, `Controllers/SetupController.cs`, wpięcie w `Startup.cs` (DI + antiforgery), `Program.cs` (tryb CLI), `CommandLineParser.cs`/`CommandLineOptions.cs` (`--bootstrap-admin`, `--admin-user`).

- CLI: `smtp4dev --bootstrap-admin --admin-user <login>`, hasło i potwierdzenie ze stdin (interaktywnie bez echa; w skrypcie dwie linie, np. `printf '%s\n%s\n' "$P" "$P" | smtp4dev --bootstrap-admin --admin-user admin`). Hasło w argumencie jest odrzucane. Kody wyjścia 0/1/2/64.
- Web: `/setup` (pod `BasePath`, jeśli ustawiony). Z tego komputera przez `http://localhost:<port>/setup`; zdalnie trzeba wkleić token z `<katalog danych>/bootstrap-token.txt` (ścieżka jest w logu startowym, sam token nie). Pola: Administrator Login, Password, Confirm Password (+ Bootstrap Token zdalnie).
- Po utworzeniu administratora: `SystemState.BootstrapCompleted = true`, `/setup` zwraca 404 na stałe, token unieważniony i plik skasowany, kolejne uruchomienie CLI kończy się kodem 2.
- Brak domyślnego konta i hasła. Polityka haseł: min. 12 znaków, lista trywialnych, bez loginu w haśle.
- **Granica etapu:** nie ma jeszcze logowania Web UI ani sesji; utworzony administrator nie daje dziś dostępu do niczego, a Web UI/API działają jak upstream (bez logowania przy `WebAuthenticationRequired=false`). Logowanie cookie, `FallbackPolicy` i ochrona SignalR/Swagger to etap 3c. `install-service.ps1` z ADR-004 pkt 1 nie istnieje w repo; instalacja usługi (`--install-service`) bez zmian.
- Testy: `Huherko.FakeSmtp.Tests/Identity/` +65 (`PasswordPolicyTests`, `BootstrapTokenStoreTests`, `AdminBootstrapServiceTests`, `AdminBootstrapCliTests`, `SetupControllerTests`): zamknięcie po użyciu i trwałość po usunięciu admina, token jednorazowy, odmowa zdalna bez tokenu i ze złym tokenem, reverse proxy i obcy `Host` traktowane jak zdalne, antiforgery, równoległe próby = jeden admin, hasło nigdy w komunikatach.
- Smoke test na prawdziwym procesie (2026-12-03): CLI tworzy admina, drugi raz kod 2, hasło w argumencie odrzucone; web: zdalny POST bez tokenu/ze złym tokenem 403, lokalny przez `X-Forwarded-For` 403, lokalny bez antiforgery 400, zdalny z tokenem 200 i plik tokenu skasowany, potem 404 także po restarcie; plik tokenu `0600`; ani hasło, ani token nie występują w logu.
- Wynik po etapie 3b: build 0 błędów (bez nowych ostrzeżeń w nowych plikach); `Huherko.FakeSmtp.Tests` bez E2E 275 / 0 / 1 (210 + 65 nowych, z `FAKESMTP_E2E_ARGS=--disableipv6`); E2E + MemoryLeak 53 / 0 / 1 (bez zmian, bootstrap nie blokuje Web UI); `SecurityGaps/` bez zmian, zielone. SmtpServer i lint nieuruchamiane ponownie (bez zmian w tych projektach i w ClientApp). Logi: `/mnt/project-files/smtp4dev-etap3b/`.

## Logowanie Web (etap 3c)

Szczegóły i uzasadnienia: ADR-019. Pliki: `Server/Identity/{AccountService,AppAuthentication,CookieAntiforgeryFilter}.cs`, `Controllers/AccountController.cs`, wpięcie w `Startup.cs` (cookie, polityki, filtr CSRF, kolejność middleware), `SetupController` (`[IgnoreAntiforgeryToken]`, link do logowania po utworzeniu konta), SPA: `ClientApp/src/{AccountState.ts,ApiClient/AccountController.ts,components/login.vue}`, `router.ts` (guard), `main.ts` (XSRF + 401), `home.vue` (menu „Change password”, „Sign out”).

- Logowanie zawsze wymagane, `WebAuthenticationRequired` ignorowane. Upstreamowy Basic Auth (`ServerOptions.Users`, plaintext) wyłączony dla Web/API.
- Anonimowo tylko: pliki SPA (strona logowania), `GET /api/account/me`, `POST /api/account/login|logout`, `/setup`. API, Swagger (`/api`, `/api/v1/swagger.json`) i hub SignalR bez sesji = 401.
- Cookie `fakesmtp.auth` (`HttpOnly`, `SameSite=Strict`, `Secure` przy HTTPS, 8 h przesuwne); sesja sprawdzana w bazie przy każdym żądaniu (`SecurityStamp`, `IsEnabled`).
- CSRF: nagłówek `X-XSRF-TOKEN` z cookie `XSRF-TOKEN` dla wszystkich POST/PUT/PATCH/DELETE z sesją cookie i dla logowania.
- Blokada: 5 nieudanych prób = 15 min; jeden ogólny komunikat błędu.
- Zmiana własnego hasła (`POST /api/account/change-password`, widok `#/change-password`) i wymuszona zmiana przy `MustChangePassword` (inne API = 403) — zrobione, bo koszt był mały. Ustawianie flagi przez admina w etapie 4.
- Tokeny API: **odłożone** (wymagają też wydawania/unieważniania i UI); kandydat na osobne zadanie po etapie 4.
- E2E: `E2E/E2EAuthHelper.cs` zakłada administratora przez `/setup` (localhost) i loguje Playwright/HttpClient; `E2ETestsWebUIBase` loguje domyślnie (`UITestOptions.SkipLogin` wyłącza), `DarkModeRendering` i `MemoryLeakStressTests` też. Nowe: `E2ETests_WebAuth` (3) i `E2ETests_WebUI_Login` (1).
- `SecurityGaps/`: żaden test nie odwrócony (żadna luka nie jest zamknięta w całości). `SignalRBroadcastsToAllClientsTests` ma dopisek, że luka jest zawężona do zalogowanych i zostaje do etapu 6.
- Testy jednostkowe: `Identity/AccountServiceTests` (logowanie, blokada z zegarem testowym, zmiana hasła), `Identity/WebAuthorizationTests` (polityki, claimy, filtr CSRF, test architektoniczny listy `[AllowAnonymous]`).
- Wynik po etapie 3c: build 0 błędów; `Huherko.FakeSmtp.Tests` bez E2E 308 / 0 / 1 (275 + 33 nowe); E2E + MemoryLeak 57 / 0 / 1 (53 + 4 nowe); lint 3 errors / 34 warnings (bez zmian); `SecurityGaps/` zielone. SmtpServer nieuruchamiany ponownie (bez zmian). Smoke test na procesie: anonimowo 401 na API/Swagger/negocjacji huba, logowanie bez tokenu 400, złe hasło 401, po zalogowaniu 200, DELETE bez nagłówka 400 i z nagłówkiem 200, po wylogowaniu 401. Logi: `/mnt/project-files/smtp4dev-etap3c/`.
- Uwaga dla wdrożeń: po aktualizacji Web UI i API wymagają konta; bez administratora najpierw `/setup` albo `--bootstrap-admin`. Aplikacja Desktop (WebView) też pokaże stronę logowania.

## Użytkownicy i role (etap 4)

Szczegóły i uzasadnienia: ADR-020. Pliki: `Server/Identity/UserAdministrationService.cs`, `Controllers/AdminUsersController.cs`, polityki w `Server/Identity/AppAuthentication.cs` (`CanMarkMessagesRead`, `CanDeleteMessages`, `HasPermission`), atrybuty w `MessagesController`, `ServerController`, `SessionsController`, `ServerLogController`, grupa administratorów w `Hubs/NotificationsHub.cs`, SPA: `ApiClient/AdminUsersController.ts`, `components/useradmin.vue`, `home.vue` (zakładka Users, `#/users`), `messagelist.vue`, `messageview.vue`, `serverstatus.vue`, `settingsdialog.vue`.

- API `api/admin/users` tylko dla Administratora: lista, tworzenie (hasło tymczasowe, `MustChangePassword=true`), zmiana roli/nazwy/`IsEnabled`/`MustChangePassword`/uprawnień, reset hasła (wymusza zmianę, czyści blokadę), odblokowanie, usuwanie. Hasła nigdy w odpowiedziach ani logach.
- Zmiana roli, stanu, uprawnień lub hasła = nowy `SecurityStamp` (sesje użytkownika wygasają od następnego żądania).
- Ochrona: brak samodegradacji, samowyłączenia i samousunięcia; ostatni aktywny administrator nie może zostać zdegradowany, wyłączony ani usunięty (409).
- Uprawnienia User (domyślnie wyłączone): `markRead`/`markAllRead` tylko z `CanMarkMessagesRead`, usuwanie tylko z `CanDeleteMessages`; administrator ma wszystko. Na razie bez zakresu (ACL w etapie 5+).
- `AdminOnly`: `POST /api/server`, sesje, log serwera, import, send/reply/relay.
- `GET /api/server` bez haseł dla wszystkich; dla User bez kont SMTP/IMAP, relay i skryptów. Zapis ustawień: puste hasło = bez zmian.
- SPA: zakładka Users dla admina; User nie widzi Sessions, Server Log, ustawień, Compose/Import/Relay/Reply; przyciski usuwania i oznaczania zgodne z uprawnieniami.
- Testy: `Identity/UserAdministrationServiceTests` (17), `WebAuthorizationTests` +2 (polityki uprawnień, mapa `AdminOnly`), `SecurityGaps/ServerApiHidesSecretsTests` (12), `SecurityGaps/SignalRAdministrativeEventsTests` (3); E2E `E2ETests_AdminUsers` (2: pełny cykl admin/User z 403 dla User, CSRF) i `WebUI/E2ETests_WebUI_AdminUsers` (1: tworzenie konta w UI, User bez zakładek admina).
- Wynik po etapie 4: build 0 błędów; `Huherko.FakeSmtp.Tests` bez E2E 339 / 0 / 1 (308 + 31 nowych) (z `FAKESMTP_E2E_ARGS=--disableipv6`); E2E + MemoryLeak 60 / 0 / 1 (57 + 3 nowe); lint 3 errors / 34 warnings (bez zmian); `SecurityGaps/` zielone. SmtpServer nieuruchamiany ponownie (bez zmian). Logi: `/mnt/project-files/smtp4dev-etap4/`.
- Uwaga dla E2E: hasło nie może zawierać loginu (polityka), stąd hasła testowe bez imion kont.

## Pola wiadomości pod ACL (etap 5a)

Szczegóły i uzasadnienia: ADR-021. Pliki: `DbModel/{Message.Acl.cs,MessageRecipient.cs}` (`Message.cs` tylko `partial`), `Data/MessageAclModelConfiguration.cs`, migracja `20261204070918_AddMessageAclFields`, `Server/Acl/{AclAddressNormalizer,MessageAclDataBuilder,MessageAclBackfillService}.cs`, wpięcia: `MessageConverter.ConvertAsync` (nowy opcjonalny parametr źródła), import w `MessagesController` (`Imported`), IMAP COPY/APPEND w `Server/Imap/SessionHandler.cs`, backfill w `Startup.cs` po migracjach. Biblioteka SMTP: `LocalEndPoint` w `IConnectionChannel`/`ISession` (domyślne składowe interfejsu), `TcpClientConnectionChannel`, `AbstractSession`, `ServerOptions.OnCreateNewSession`.

- Na każdej kopii wiadomości (per mailbox): nadawca z koperty i z nagłówka From z domenami, `Message-ID`, zdalny IP (tekst + 16 bajtów pod CIDR), HELO, lokalny adres i port listenera, login SMTP AUTH; tabela `MessageRecipients` z RCPT TO (adres znormalizowany, domena, `IsDelivered` dla tej kopii).
- `AclDataSource` mówi, skąd są dane (`Pending`/`Smtp`/`Backfilled`/`Imported`/`ImapAppend`), `AclDataGaps` jawnie oznacza braki. Wiadomości sprzed etapu po backfillu mają zawsze brak `LocalEndpoint` i `AuthenticatedUser`, a bez zachowanej sesji także brak IP i HELO.
- Normalizacja: małe litery, domena w Unicode (Punycode zdekodowany), NFC. **Etap 5c musi używać `AclAddressNormalizer` do wartości reguł.**
- Bez reguł, bez egzekwowania i bez zmian w API/UI.
- Testy: `Huherko.FakeSmtp.Tests/Acl/` (49: normalizacja, konwerter, migracja w górę i w dół na bazie ze starymi wierszami, backfill z brakami, kopie per mailbox, idempotencja, IP po przycięciu sesji, zapytanie CIDR w SQL, kaskada), `smtpserver/Rnwood.SmtpServer.Tests/LocalEndPointTests.cs` (4).
- Wynik po etapie 5a: build 0 błędów; `Rnwood.SmtpServer.Tests` 235 / 6 / 1 (231 + 4 nowe, te same 6 środowiskowych IPv6); `Huherko.FakeSmtp.Tests` bez E2E 388 / 0 / 1 (339 + 49 nowych, z `FAKESMTP_E2E_ARGS=--disableipv6`); E2E + MemoryLeak 60 / 0 / 1 (bez zmian); `SecurityGaps/` zielone; lint nieuruchamiany (bez zmian w ClientApp). Smoke test na procesie: wysyłka SMTP z kopertą różną od nagłówka i odbiorcą IDN zapisuje wszystkie pola (`AclDataSource=Smtp`, brak braków, port listenera 2526), a po ręcznym cofnięciu wiersza do `Pending` restart uzupełnia go backfillem z brakami `LocalEndpoint`+`AuthenticatedUser`.
- Znane ograniczenie: stare wiadomości z domeną IDN z myślnikiem w etykiecie ACE mają adresy zepsute przez upstreamowy `PunyCodeReplacer` i backfill ich nie naprawi (ADR-021).
- Logi: `/mnt/project-files/smtp4dev-etap5a/`.

## Reguły ACL i zakres wiadomości (etap 5c)

Szczegóły i uzasadnienia: ADR-022. Pliki: `DbModel/AccessRule.cs` (`AccessRuleGroup`, `AccessRule`, `AccessRuleType`, `AccessRuleGroupOperator`), `Data/AccessRuleModelConfiguration.cs`, `Data/AclDbFunctions.cs` (`BytesBetween` → porównanie BLOB w SQL), migracja `20261204073046_AddAccessRules`, `Server/Acl/{AccessRuleValueNormalizer,AccessPrincipal,MessageAccessService}.cs`, wpięcia: jedna linia w `FakeSmtpDbContext` (+2 `DbSet`), rejestracja `IMessageAccessService` (scoped) w `Startup.cs`.

- Typy: `RECIPIENT_EMAIL` (odbiorca z koperty dostarczony do tej kopii, `EXISTS` na `MessageRecipients`), `ENVELOPE_SENDER`, `HEADER_FROM`, `SENDER_DOMAIN` (koperta OR nagłówek), `SOURCE_IP`, `SOURCE_IP_SUBNET` (zakres na `ClientAddressBytes`), `SMTP_LISTENER` (`port` albo `adres:port`). Dopasowanie dokładne po normalizacji `AclAddressNormalizer`, bez wildcardów.
- `IMessageAccessService`: `GetPrincipalAsync(userId)` → `AccessPrincipal` (Administrator / User z drzewem grup / `None`), `GetScopePredicate`, `ApplyScope(IQueryable<Message>, principal)`. Administrator = wszystko; User bez reguł, wyłączony albo nieznany = nic; reguły w grupie głównej łączone OR; model ma grupy zagnieżdżone i AND (UI v1 pokaże tylko OR).
- Braki danych: flaga w `AclDataGaps` wyłącza dopasowanie reguł danego typu dla tego wiersza; wiersze `Pending` niewidoczne dla User; niepoprawna wartość reguły nie dopasowuje niczego.
- Predykat jest tłumaczony w całości na SQL (test `ToQueryString` + `Count`/`Skip`/`Take` na SQLite).
- **Granica etapu:** nic jeszcze nie woła `ApplyScope`; brak API/UI do zarządzania regułami (UI admina to etap 10; testy etapu 6 mogą zakładać reguły bezpośrednio w bazie). `GetAuthorizedMessageAsync` z ADR-005 dojdzie w etapie 6.
- Testy: `Huherko.FakeSmtp.Tests/Acl/AccessRuleValueNormalizerTests.cs` (44) i `MessageAccessServiceTests.cs` (30): każdy typ reguły, OR, AND i grupy zagnieżdżone, braki danych (import, backfill, flagi), `Pending`, kopie per mailbox, reguły innego użytkownika, ładowanie z bazy, kaskada przy usunięciu użytkownika, typ zapisany jako tekst, migracja w dół i w górę.
- Wynik po etapie 5c: build 0 błędów; `Huherko.FakeSmtp.Tests` bez E2E 462 / 0 / 1 (388 + 74 nowe, z `FAKESMTP_E2E_ARGS=--disableipv6`); E2E + MemoryLeak 60 / 0 / 1 (bez zmian); `SecurityGaps/` zielone (bez zmian, żadna luka jeszcze nie zamknięta). SmtpServer i lint nieuruchamiane (bez zmian w tych projektach i w ClientApp).
- Logi: `/mnt/project-files/smtp4dev-etap5c/`.

## ACL w Web API i SignalR (etap 6)

Szczegóły i uzasadnienia: ADR-023. Pliki: `Data/{IMessagesRepository,MessagesRepository}.cs` (metody `*InScope`), `Server/Acl/MessageAccessService.cs` (`GetPrincipalAsync(ClaimsPrincipal)`, `GetAuthorizedMessageAsync`), `Controllers/{MessagesController,MailboxesController,SessionsController}.cs`, `Hubs/{NotificationsHub,NotificationsSender,ConnectedUsersRegistry}.cs`, wpięcia: `Startup.cs` (DI), `Server/FakeSmtpServer.cs` (odbiór + retencja), `Server/Imap/SessionHandler.cs` (powiadomienia).

- Każdy odczyt i zmiana wiadomości w Web/API idzie przez zakres principala z cookie, ładowany z bazy przy każdym żądaniu. Kolejność: scope → mailbox/folder → wyszukiwanie → sortowanie → stronicowanie; `RowCount` po zakresie.
- Wszystkie endpointy `{id}` (treść, RAW, źródło, EML, plaintext, HTML, części/załączniki, `markRead`, `DELETE`): wiadomość spoza zakresu = 404 identyczne jak dla nieistniejącej. `markAllRead` i `DELETE /*` tylko w zakresie. Uprawnienia z etapu 4 nadal wymagane.
- `GET /api/mailboxes` i `GET /api/messages/folders` dla User pokazują tylko mailboxy/foldery z wiadomościami w zakresie.
- `ResponseCache` treści: `Client` zamiast `Any` (bez współdzielonego cache między użytkownikami).
- Sesje SMTP zostają `AdminOnly`; brak sesji = 404 zamiast 500.
- SignalR: hub bez publicznych metod; `messageschanged`/`folderschanged` tylko do podłączonych użytkowników z wiadomością w zakresie (`Clients.Users`), odbiorcy przy usuwaniu liczeni przed usunięciem. IMAP powiadamia po mailboxie (ograniczenie do etapu 8).
- Testy: `Acl/MessageAccessControllerTests.cs` (30: dwóch użytkowników, każdy endpoint `{id}` cudzy vs nieistniejący vs własny, wyszukiwanie, stronicowanie, mailboxy, foldery, markRead/delete/markAll/deleteAll, użytkownik bez reguł, wyłączony, anonimowy, zmiana reguł), `Acl/ControllersUseOnlyScopedAccessTests.cs` (test architektoniczny na źródłach kontrolerów), `SecurityGaps/SignalRPerUserMessageEventsTests.cs` (7, odwrócony test luki), `SignalRAdministrativeEventsTests` przepisany na `NotificationsSender`, E2E `E2ETests_MessageAcl` (prawdziwy proces: reguły w pliku bazy, API po ID/RAW/załącznik, SignalR alice vs bob, próba wywołania metody huba). `E2ETestContext.DbPath` dodany dla testów zakładających reguły w bazie. Stare testy kontrolerów dostają `TestAccess.Administrator`.
- Wynik po etapie 6 (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 błędów; `Huherko.FakeSmtp.Tests` bez E2E 510 / 0 / 1 (462 + 48 nowych); E2E + MemoryLeak 61 / 0 / 1 (60 + 1 nowy); `SecurityGaps/` zielone. SmtpServer i lint nieuruchamiane (bez zmian w tych projektach i w ClientApp). Kontrola testu E2E: podmiana wysyłki na `Clients.All` daje czerwony test (bob dostaje zdarzenie alice).
- Logi: `/mnt/project-files/smtp4dev-etap6/`.

## Wyszukiwanie i liczniki w zakresie ACL (etap 7)

Szczegóły i uzasadnienia: ADR-024. Pliki: `Server/Search/{MessageSearchQuery,InvalidSearchQueryException}.cs`, `Controllers/MessagesController.cs` (`GetSummaries` + `[FromQuery] MessageSearchQuery`, biała lista sortowania, walidacja stronicowania, `GET counts`), `Data/{IMessagesRepository,MessagesRepository}.cs` (filtr w `GetMessageSummariesInScope`, `GetMessageCountsInScope`), `DbModel/Projections/MessageCountsProjection.cs`, `Server/Acl/MessageAccessService.cs` (`RulePredicate` publiczne i wspólne z wyszukiwaniem), `DbModel/Message.Acl.cs` + `Server/Acl/MessageAclDataBuilder.cs` (`HeaderCc`), migracja `20261204084428_AddMessageHeaderCc`, SPA: `ApiClient/{MessageSearchCriteria,MailboxCounts,MessagesController}.ts`, `components/messagelist.vue`, `css/site.css`.

- `GET /api/messages` przyjmuje kryteria Basic (`from`, `to`, `subject`, `messageId`) i Advanced (`cc`, `receivedFrom`, `receivedTo`, `sourceIp` adres lub CIDR, `listener` port lub adres:port, `hasAttachments`, `mailFrom`, `rcptTo`), łączone AND, także z `searchTerms`. Kolejność: zakres → mailbox/folder → filtry → sortowanie → stronicowanie, wszystko w SQL.
- Błędne kryterium, `sortColumn` spoza białej listy, `page < 1`, `pageSize` spoza 1–1000 → 400 z nazwą pola. Sortowanie stabilne (drugi klucz `Id`).
- `GET /api/messages/counts`: wszystkie i nieprzeczytane per mailbox i folder, tylko w zakresie i tylko dla mailboxów/folderów widocznych w `GET /api/mailboxes` i `.../folders`.
- UI: przycisk **Filters** z panelem pól, liczba aktywnych kryteriów, błędy przy polach; liczba nieprzeczytanych przy mailboxach i folderach.
- `rcptTo` dopasowuje tylko odbiorców dostarczonych do tej kopii; `mailFrom` pomija kopertę oznaczoną jako brak danych (import).
- Testy: `Acl/MessageSearchAclTests.cs` (49: każde kryterium dla alice/bob/admin, zakres dat, AND z `searchTerms`, inne mailboxy/foldery, ukryci odbiorcy, braki danych, znaki specjalne, cały filtr w SQL, stronicowanie i sortowanie po 7 kolumnach/kierunkach, walidacja 400, liczniki zgodne z widocznymi mailboxami/folderami, liczniki po oznaczeniu wspólnej wiadomości, `HeaderCc` z IDN), `Acl/MessageHeaderCcMigrationTests.cs` (1: backfill z `MimeMetadata`, w dół i w górę), E2E `E2ETests_MessageSearchAcl` (prawdziwy proces, dwóch użytkowników, kryteria, liczniki, 400, 401) i `E2ETests_WebUI_SearchMessages.FiltersPanelSearchesBySubject`. `AclWorld.AddMessage(TestMessageSpec)` pozwala ustawić kopertę, Cc, Message-ID, IP, listener i datę. Testy migracji etapu 5a migrują teraz do najnowszej migracji (model EF ma kolumny z kolejnych etapów). Kontrola: liczniki liczone bez zakresu dają czerwone testy.
- Wynik po etapie 7 (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 błędów; `Huherko.FakeSmtp.Tests` bez E2E 560 / 0 / 1 (510 + 50 nowych); E2E + MemoryLeak 63 / 0 / 1 (61 + 2 nowe); lint 3 errors / 34 warnings (bez zmian); `SecurityGaps/` zielone. SmtpServer nieuruchamiany (bez zmian w bibliotece).
- Logi: `/mnt/project-files/smtp4dev-etap9/` (wcześniejsze w `smtp4dev-etapN/`).

## IMAP z kontami z bazy i ACL (etap 8)

Szczegóły i uzasadnienia: ADR-025. Pliki: `Server/Imap/ImapAccess.cs` (`ImapIdentity`, `ImapView`, `ImapAccessResolver`, `ImapAuthenticator`), `Server/Imap/SessionHandler.cs` (wszystkie handlery przez widok sesji), `Server/ImapServer.cs` (fallback IPv4), `Server/Identity/AccountService.cs` (przeciążenie z nazwą kanału w logu), `Server/Settings/{ServerOptions,ServerOptionsSource}.cs` + `CommandLineParser.cs` + `appsettings.json` (`ImapAllowAnonymous`, `--imapallowanonymous`), `imapserver/New.LumiSoft.Net/IMAP/Server/IMAP_Session.cs` (APPEND po odmowie nie zawiesza sesji).

- `IMAP LOGIN` = konto z bazy: ten sam hasher, normalizacja loginu i blokada co Web (licznik wspólny). Konto wyłączone, bez hasła albo z wymuszoną zmianą hasła nie loguje się. Hasła z `ServerOptions.Users` i `AuthenticationRequired` nie dotyczą IMAP. Anonimowy IMAP domyślnie wyłączony; `ImapAllowAnonymous=true` daje widok mailboxa tylko do odczytu, tylko loginom, które nie są kontami.
- Widok liczony z bazy przy każdym poleceniu: wyłączenie konta, zmiana hasła/roli/uprawnień (`SecurityStamp`) i zmiana reguł działają od następnego polecenia.
- User: jeden wirtualny `INBOX` = zakres ACL ze wszystkich mailboxów; LIST tylko `INBOX`, inne foldery jak nieistniejące; EXISTS/UNSEEN/STATUS/SEARCH/FETCH w SQL po zakresie; FETCH sprawdza każde ID w widoku. Administrator: mailbox jak w upstream (`DefaultMailbox` z `Users` dla loginu albo `Default`).
- `STORE \Seen` tylko z `CanMarkMessagesRead`, `\Deleted` tylko z `CanDeleteMessages` (`NO [NOPERM]`, bez uprawnień SELECT = `READ-ONLY`, `PERMANENTFLAGS` tylko dozwolone); APPEND/COPY/CREATE/DELETE/RENAME tylko Administrator. `\Deleted` usuwa od razu jak w upstream.
- UIDVALIDITY wirtualnego INBOX zależy od reguł użytkownika (zmiana reguł = klient czyści cache).
- Powiadomienia SignalR po IMAP: po ID (oznaczenie, usunięcie, COPY, APPEND); usunięcie folderu liczy odbiorców przed usunięciem. Ograniczenie z etapu 6 zamknięte.
- IMAP startuje bez IPv6 w systemie (tylko IPv4, ostrzeżenie w logu); `--disableipv6` nie jest już potrzebne dla IMAP. Kandydat na osobny PR upstream razem z poprawką APPEND w LumiSoft.
- Upstreamowe E2E IMAP logują się teraz jako administrator E2E (`AuthenticateImapAsAdmin`, `ImapAdminLoginCommand` w `E2ETests`), bo anonimowy IMAP jest wyłączony. POP3 E2E od etapu 9 też na koncie administratora (`AuthenticatePop3AsAdmin`).
- Testy: `Acl/ImapAclTests.cs` (32 z klientem MailKit i surową sesją IMAP przeciw serwerowi IMAP w procesie testu: logowanie, blokada, konto wyłączone, wymuszona zmiana hasła, hasła z konfiguracji odrzucone, dwóch użytkowników, LIST/SELECT/SEARCH/STATUS/FETCH po UID cudzej wiadomości, uprawnienia `\Seen`/`\Deleted`, niejawne `\Seen`, operacje modyfikujące, administrator, zmiany konta i reguł w trakcie sesji, UIDVALIDITY, powiadomienia, APPEND nie zawiesza sesji, anonimowy po włączeniu), `TestHelpers/ImapAclHarness.cs` (serwer IMAP w procesie + `RawImapSession`), `SecurityGaps/ImapFetchIgnoresMailboxTests` odwrócony (3, `SecurityGapFixed`), E2E `E2ETests_ImapAcl` (prawdziwy proces: anonimowy i hasło tymczasowe odrzucone, alice/bob z różnymi regułami i uprawnieniami, FETCH cudzej, odmowa STORE/APPEND, usunięcie przez IMAP wysyła `messageschanged` do boba). `AclWorld` zapisuje wiadomości z CRLF (parser LumiSoft wymaga CRLF) i ma `UpdateUser`/`SetPassword`. Kontrola: FETCH z całej bazy i widok User bez zakresu dają 11 czerwonych testów.
- Wynik po etapie 8 (Release): build 0 błędów; `Huherko.FakeSmtp.Tests` bez E2E 594 / 0 / 1 (560 + 34: 32 nowe w `Acl/ImapAclTests.cs`, test luki FETCH 1 → 3); E2E + MemoryLeak (z `FAKESMTP_E2E_ARGS=--disableipv6`) 64 / 0 / 1 (63 + 1 nowy); bez `--disableipv6` `MemoryLeak...QuickCI` i `E2ETests_ImapAcl` też zielone (dawny czerwony z baseline wynikał z IMAP bez IPv4). `SecurityGaps/` zielone. SmtpServer i lint nieuruchamiane (bez zmian w bibliotece SMTP i w ClientApp). Smoke test na procesie bez `--disableipv6`: IMAP nasłuchuje na `0.0.0.0` z ostrzeżeniem o braku IPv6, `LOGIN user password` = NO, administrator z bazy loguje się i widzi `INBOX`/`Sent`, hasło nie trafia do logu.
- Logi: `/mnt/project-files/smtp4dev-etap8/`.

## POP3 z kontami z bazy i ACL (etap 9)

Szczegóły i uzasadnienia: ADR-026. Pliki: `Server/MailAccess/MailAccess.cs` (dawny `Server/Imap/ImapAccess.cs`, wspólny dla IMAP i POP3, typy `Mail*`, `MailProtocol`), `Server/Pop3/Pop3Access.cs` (`Pop3MaildropEntry`, `Pop3Command`, `Pop3Transaction`), `Server/Pop3/Pop3Security.cs`, `Server/Pop3/Pop3SessionContext.cs` (`Identity`, `Maildrop`, `MarkedForDeletion`), `Server/Pop3/CommandHandlers/*` (wszystkie przez widok, nowy `TopCommand`), `Server/Pop3/Pop3Server.cs` (bez repozytorium na całą sesję, rejestracja TOP), `Server/Settings/{ServerOptions,ServerOptionsSource}.cs` + `CommandLineParser.cs` + `appsettings.json` (`Pop3AllowAnonymous`, `Pop3DeleteEnabled`, `--pop3allowanonymous`, `--pop3deleteenabled`).

- `USER`/`PASS` = konto z bazy (hasher, normalizacja, wspólna blokada z Web i IMAP); konto wyłączone, bez hasła albo z wymuszoną zmianą hasła nie loguje się; hasła z `ServerOptions.Users` nie działają. Błąd zawsze `-ERR [AUTH] Authentication failed`, USER nie zdradza, czy konto istnieje. Anonimowy POP3 domyślnie wyłączony; `Pop3AllowAnonymous=true` = mailbox upstream tylko do odczytu, tylko dla loginów spoza kont.
- User: maildrop = zakres ACL ze wszystkich mailboxów i folderów (jak wirtualny INBOX IMAP). Administrator: INBOX mailboxa upstream (`DefaultMailbox` z `Users` albo `Default`).
- Maildrop ustalany przy PASS, numery stałe przez sesję (RFC 1939). Widok liczony przy każdym poleceniu: STAT/LIST/UIDL/RETR/TOP tylko w widoku; wiadomość, która wypadła z zakresu lub została usunięta, znika, pozostałe zachowują numery. Konto wyłączone albo ze zmienionym `SecurityStamp` = `-ERR [AUTH]` i zamknięcie sesji przy następnym poleceniu.
- `DELE` domyślnie wyłączone (`Pop3DeleteEnabled=false`, `-ERR`, także dla Administratora). Po włączeniu: Administrator albo User z `CanDeleteMessages`, tylko w widoku. DELE oznacza, RSET cofa, usuwa QUIT (ponownie sprawdza ustawienie, uprawnienie i widok); zerwane połączenie nic nie usuwa. Zmiana względem upstream: tam DELE usuwał od razu.
- Powiadomienia SignalR po usunięciu: `DeleteMessageInScope`, po ID, odbiorcy liczeni przed usunięciem.
- Przy okazji: `TOP` (ogłaszany w CAPA, a nieobsługiwany) działa; `Pop3SecureConnectionRequired` wreszcie działa (bez TLS USER/PASS odrzucone, CAPA bez USER); STLS tylko przed logowaniem i raz; usunięte diagnostyczne liczenie całej bazy w STAT/LIST/RETR.
- Upstreamowe E2E `E2ETests_Pop3_RetrieveAnd_Delete` (3 tryby TLS) loguje się jako administrator E2E (`AuthenticatePop3AsAdmin`) i włącza `--pop3deleteenabled`. Testy jednostkowe handlerów (`Server/Pop3/CommandHandlersTests`) i integracyjny RETR działają na prawdziwych usługach (`AclWorld`) i koncie z bazy.
- Testy: `Acl/Pop3AclTests.cs` (36 z MailKit i surową sesją POP3 przeciw serwerowi POP3 w procesie: logowanie, jednakowa odpowiedź dla nieznanego konta, blokada, konto wyłączone, wymuszona zmiana hasła, hasła z konfiguracji, USER/PASS poza stanem AUTHORIZATION, polecenia przed logowaniem, CAPA, dwóch użytkowników, brak reguł, administrator, STAT/LIST/UIDL/RETR/TOP poza zakresem, stabilne UIDL, TOP, DELE wyłączone, brak uprawnienia, usunięcie przy QUIT z powiadomieniami, RSET, zerwane połączenie, utrata uprawnienia lub zakresu przed QUIT, administrator usuwa, zmiany konta/reguł/wiadomości w trakcie sesji, anonimowy po włączeniu, `Pop3SecureConnectionRequired`), `TestHelpers/Pop3AclHarness.cs` (serwer POP3 w procesie + `RawPop3Session`), `TestHelpers/AclServerServices.cs` (usługi wspólne z `ImapAclHarness`), `SecurityGaps/Pop3PassAcceptsAnyPasswordTests` odwrócony (4, `SecurityGapFixed`), E2E `E2ETests_Pop3Acl` (prawdziwy proces: anonimowy i hasło tymczasowe odrzucone, alice/bob z różnymi regułami, bob bez uprawnienia dostaje odmowę DELE, alice usuwa wspólną wiadomość przy QUIT i bob dostaje `messageschanged`). Kontrola: POP3 bez zawężenia (widok = cała baza) daje 8 czerwonych testów.
- Wynik po etapie 9 (Release): build 0 błędów; `Huherko.FakeSmtp.Tests` bez E2E 638 / 0 / 1 (594 + 44: 36 nowych w `Acl/Pop3AclTests.cs`, test luki POP3 3 → 4, handlery POP3 +7: DELE wyłączone, TOP, 5 przypadków cięcia TOP); E2E + MemoryLeak (z `FAKESMTP_E2E_ARGS=--disableipv6`) 65 / 0 / 1 (64 + 1 nowy `E2ETests_Pop3Acl`, 3 upstreamowe POP3 zielone na koncie administratora). `SecurityGaps/` zielone. SmtpServer i lint nieuruchamiane (bez zmian w bibliotece SMTP i w ClientApp).
- Logi: `/mnt/project-files/smtp4dev-etap9/`.

## API i UI reguł dostępu (etap 10a)

Szczegóły i uzasadnienia: ADR-027. Pliki: `Server/Acl/AccessRuleAdministrationService.cs` (odczyt, zamiana drzewa, walidacja z nazwą pola, wersja, podgląd), `Controllers/AdminAccessRulesController.cs`, `Hubs/NotificationsSender.cs` (`OnUserScopeChanged`), `Server/Identity/UserAdministrationService.cs` (`AccessRuleCount`), `Startup.cs` (rejestracja DI), `ClientApp/src/ApiClient/AccessRulesController.ts`, `ClientApp/src/components/useraccessrules.vue`, `useradmin.vue`.

- API tylko dla Administratora: `GET/PUT api/admin/users/{id}/access-rules`, `GET/POST .../preview`, `GET api/admin/access-rule-types`. PUT zastępuje całe drzewo; body `{"rules":[...]}` (jedna grupa OR, model v1) albo `{"groups":[...]}` (pełny model z AND i zagnieżdżeniem), opcjonalnie `expectedVersion` (409 przy cudzej zmianie).
- Wartości normalizowane `AccessRuleValueNormalizer` przy zapisie; błędy `400 ValidationProblemDetails` z nazwą pola (`rules[0].value`, `groups[0].operator`, ...), wszystkie naraz, bez częściowego zapisu. Limity 200 reguł / 50 grup / 4 poziomy / 1000 znaków.
- Zmiana działa od następnego żądania Web, polecenia IMAP i polecenia POP3 (nic nie jest cache'owane), bez restartu i bez wylogowania; otwarte SPA użytkownika dostaje `mailboxeschanged` + `messageschanged("*")` i odświeża listy.
- Podgląd „co widzi użytkownik”: liczba, nieprzeczytane, mailboxy i 10 najnowszych wiadomości, dla zapisanych reguł albo dla niezapisanych z formularza; to samo `ApplyScope` co egzekwowanie.
- UI: zakładka Users ma kolumnę „Access” (liczba reguł / „No rules” / „All messages”) i przycisk „Access rules” z edytorem jednej grupy OR, podglądem i zapisem; drzewo spoza v1 tylko do odczytu. Zrzut: `/mnt/project-files/smtp4dev-etap10a/access-rules-dialog.png`.
- E2E etapów 6–9 ustawiają reguły przez API (`E2EAuthHelper.SetRecipientRulesAsync`) zamiast zapisu do pliku bazy (`E2ETestContext.DbPath` zostaje, nieużywany przez te testy).
- Testy: `Acl/AccessRuleAdministrationTests.cs` (27), `Identity/WebAuthorizationTests` (mapa polityk + nowy kontroler), E2E `E2ETests_AccessRules` (API, 403 dla User, 400, 409, Web + otwarta sesja IMAP + POP3 od razu po zmianie, SignalR) i `WebUI/E2ETests_WebUI_AccessRules` (administrator ustawia regułę w UI, użytkownik bez przeładowania widzi tylko swoje).
- Wynik po etapie 10a (Release): build 0 błędów; `Huherko.FakeSmtp.Tests` z filtrem `FullyQualifiedName!~E2E` (z `MemoryLeakStressTests`) 666 / 0 / 1 (+27 w `AccessRuleAdministrationTests`), E2E (`FullyQualifiedName~E2E`, `FAKESMTP_E2E_ARGS=--disableipv6`) 66 / 0 / 0 (+2 nowe; E2E etapów 6–9 zielone na API reguł). `npm run lint` 3 errors / 34 warnings (bez zmian), `jest` nie startuje jak w baseline (`jest.config.js` jako ES module). SmtpServer nieuruchamiany (bez zmian w bibliotece).
- Logi: `/mnt/project-files/smtp4dev-etap10a/`.

## Relay za zgodą administratora i bezpieczne domyślne (etap 10b)

Szczegóły i uzasadnienia: ADR-028. Pliki: `Server/Settings/RelayOptions.cs`, `RelayOptionsSource.cs`, `Server/Relay/ExternalDeliveryDisabledException.cs`, `Server/RelayResult.cs`, `Server/FakeSmtpServer.cs` (blokada w `TryRelayMessage` i `Send`, `serverchanged` po zmianie `RelayOptions`), `Startup.cs` (fabryka `SmtpClient`), `Controllers/MessagesController.cs` (409), `Controllers/ServerController.cs` i `ApiModel/Server.cs` (`relayEnabled`, `relayExternalDeliveryAllowed`, `maxMessageSize`), `CommandLineParser.cs` (`--relayenabled`), `Service/HostingEnvironmentHelper.cs`, `appsettings.json`, ClientApp: `settingsdialog.vue`, `serverstatus.vue`, `messagelist.vue`, `messageview.vue`, `ApiClient/Server.ts`.

- `RelayOptions.Enabled` domyślnie `false`: bez niej nic nie łączy się z serwerem relay, nawet przy ustawionym `SmtpServer`, `AutomaticEmails` i `AutomaticRelayExpression` (skrypt nie jest nawet uruchamiany). Dotyczy auto-relay, Relay, Reply i Compose. Druga warstwa w fabryce `SmtpClient`.
- Administrator przy wyłączonej fladze: `409 ProblemDetails` („External relay and delivery are disabled”, wskazówka „Settings > Message Relay”). User: 403 na `send`/`reply`/`relay` i `POST /api/server` (bez zmian od etapu 4), nie widzi konfiguracji relay.
- Włączenie: przełącznik w Settings > Message Relay (z potwierdzeniem), `--relayenabled` albo `RelayOptions__Enabled=true`. Działa bez restartu; SPA dostaje `serverchanged`. Pasek administratora pokazuje `External relay: OFF/ON`; Compose/Relay/Reply wyłączone z podpowiedzią.
- Domyślne: `MaxMessageSize` 50 MB (`0` = bez limitu, pole w Settings > General), `Urls` `http://127.0.0.1:5000`. Zmienione w `appsettings.json` (odstępstwo od ADR-015 opisane w ADR-028).
- Naprawiony błąd upstream: `--baseappdatapath`/`--nousersettings` były ignorowane przy zapisie ustawień z Web (zapis szedł do `%APPDATA%/smtp4dev`, którego proces nie czytał). Przy `--nousersettings` ustawienia są teraz zablokowane; E2E zapisujące ustawienia używają `E2ETestOptions.UserSettingsDir`.
- Co zostaje: Remote HTML/JavaScript (ADR-011: `sandbox` iframe, CSP, sanitizacja po stronie serwera, przełącznik sanitizacji tylko dla Administratora) to etap 10c; TUI nie ma przełącznika relay (zachowuje bieżącą wartość); audyt w DB w etapie 14.
- Testy: `Relay/ExternalRelayTests.cs` (12: domyślne w kodzie i `appsettings.json`, CLI, blokada auto-relay i ręcznego relay bez połączenia, „not configured”, kontrola pozytywna z próbą połączenia, `Send`), `Relay/ExternalRelayApiTests.cs` (8: 409 na Relay/Send/Reply, 200 gdy dozwolone, stan relay w `GET /api/server`, User bez konfiguracji relay), `Hosting/HostingEnvironmentHelperTests.cs` (2), E2E `E2ETests_ExternalRelay` (prawdziwy proces z udawanym serwerem SMTP `TestHelpers/FakeSmtpRelayServer`: auto-relay, Relay, Reply, Compose bez połączenia; 409; User 403; po włączeniu przez administratora w ustawieniach te same ścieżki dostarczają 3 wiadomości; po wyłączeniu znowu nic), `WebUI/E2ETests_WebUI_ExternalRelay` (znacznik OFF, Compose wyłączony, alert w ustawieniach, niezapisany przełącznik nie zmienia paska, User bez znacznika/ustawień/Compose). Kontrola: wyłączenie blokady w `TryRelayMessage` daje 6 czerwonych testów, w tym E2E.
- Wynik po etapie 10b (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 błędów; `Huherko.FakeSmtp.Tests` z filtrem `FullyQualifiedName!~E2E` 688 / 0 / 1 (666 + 22 nowe), E2E (`FullyQualifiedName~E2E`) 68 / 0 / 0 (66 + 2 nowe); po poprawce kopii obiektu serwera w dialogu ponownie wszystkie `WebUI` 38 / 0 / 0. `npm run lint` 3 errors / 34 warnings (bez zmian). SmtpServer nieuruchamiany (bez zmian w bibliotece).
- Logi i zrzut: `/mnt/project-files/smtp4dev-etap10b/` (`relay-settings.png`).

## Bezpieczne renderowanie HTML (etap 10c)

Szczegóły i uzasadnienia: ADR-029. Pliki: `Server/Html/MessageHtmlSanitizer.cs`, `Server/Html/ContentSecurityHeaders.cs`, `Controllers/MessagesController.cs` (`GetMessageHtml(id, sanitize)`, `GetPartContent`), `ApiModel/Message.cs` (`Content-Disposition`), `Startup.cs` (`nosniff` globalnie), ClientApp: `messageviewhtml.vue`, `messagepartpreview.vue`, `messagecompose.vue`, `messageclientanalysis.vue`, `messagehtmlvalidation.vue`, `ApiClient/MessagesController.ts` (`getMessageHtmlForDisplay`).

- Podgląd HTML: `iframe` z `sandbox="allow-popups allow-popups-to-escape-sandbox"` (bez skryptów i bez dostępu do aplikacji; popups tylko dla klikniętych linków), CSP wstrzykiwane do `srcdoc` jako `<meta>`, `<base target="_blank">` w HTML zamiast w `@load`.
- `GET /api/messages/{id}/html`: zawsze sanitizowany na serwerze; `?sanitize=false` tylko Administrator (inni 403), `DisableMessageSanitisation` działa tylko dla Administratora. Nagłówki: CSP z `sandbox`, `nosniff`, `X-FakeSmtp-Html-Sanitized`, `X-FakeSmtp-Html-Modified`, `Cache-Control: private, no-cache`. Obrazy `cid:` osadzane jako `data:` (do 5 MB/obraz, 20 MB/wiadomość), bo ramka sandbox nie wysyła ciasteczka `SameSite=Strict`.
- Przycisk „Disable (DANGER!)” tylko dla Administratora; po wyłączeniu nadal sandbox i CSP bez skryptów/ramek/formularzy, zdalne obrazy dozwolone.
- Części: `nosniff` zawsze; `download=true` = `attachment`; inline tylko obrazy rastrowe, SVG, PDF, `text/plain`, `text/html`; reszta i części złożone jako `attachment`; CSP z `sandbox` poza PDF. Podgląd obrazów w `iframe sandbox=""`, PDF bez sandbox (przeglądarka PDF wymaga), `data-preview="pdf"`.
- Walidacja HTML i analiza klientów dostają oryginał przez `/source`; cytat w odpowiedzi zawsze sanitizowany.
- Testy: `Server/Html/MessageHtmlSanitizerTests` (60), `Controllers/MessageHtmlSecurityTests` (13), `SecurityGaps/HtmlIframeWithoutSandboxTests` odwrócony (4), E2E `WebUI/E2ETests_WebUI_SafeHtmlRendering` (2, lokalny serwer HTTP liczy żądania). `TestMessageSpec` ma `HtmlBody` i `Attachments`; `AclWorld.MessagesControllerFor(user, serverOptions)`. Zmieniona asercja w `Acl/MessageAccessControllerTests` (obraz `cid:` jako `data:` zamiast adresu części).
- Wynik po etapie 10c (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 błędów; `Huherko.FakeSmtp.Tests` z filtrem `FullyQualifiedName!~E2E` 763 / 0 / 1 (688 + 75 nowych); E2E (`FullyQualifiedName~E2E`) 70 / 0 / 0 (68 + 2 nowe). `npm run lint` 3 errors / 34 warnings (bez zmian). SmtpServer nieuruchamiany (bez zmian w bibliotece).
- Logi i zrzut: `/mnt/project-files/smtp4dev-etap10c/` (`sanitized-html-user.png`).

## Listenery SMTP (etap 11a)

Szczegóły i uzasadnienia: ADR-030. Pliki: `DbModel/Listener.cs`, `Data/ListenerModelConfiguration.cs`, migracja `20261204151815_AddListeners`, `Server/Listeners/` (`ListenerModel.cs`, `ListenerAddress.cs`, `DefaultListeners.cs`, `LocalAddressProvider.cs`, `ListenerValidator.cs`, `ListenerStore.cs`, `ListenerManager.cs`), `Server/FakeSmtpServer.cs` (`IListenerHost`, instancja SMTP per listener), `Controllers/AdminListenersController.cs`, `Controllers/ServerController.cs` (konflikt portów przy zapisie ustawień), `Startup.cs` (DI).

- Etap 11 podzielony: 11a = SMTP + model + walidacja + menedżer + API; 11b = IMAP/POP3 przez ten sam menedżer + UI.
- Listener domyślny (każdy protokół) wynika z `ServerOptions` i nie ma wiersza w bazie (odstępstwo od seeda z ADR-010, powód w ADR-030): CLI, zmienne środowiskowe, ustawienia i `--smtpport=0` działają jak upstream. W bazie są tylko dodatkowe listenery administratora.
- Zmiany transakcyjne: walidacja → start nowej instancji → stop starej → zapis; przy tym samym porcie stop → start → rollback. Nieudany start = 409 `StartFailed` (+ `rolledBack`), baza bez zmian; błąd zapisu cofa zmianę w procesie.
- `SMTP_LISTENER` dalej dopasowuje `LocalPort`/`LocalAddress` wiadomości (bez `ListenerId`).
- API: `GET/POST /api/admin/listeners`, `GET/PUT/DELETE /api/admin/listeners/{id}`, `POST /api/admin/listeners/validate`; tylko Administrator; `expectedVersion` → 409.
- Testy: `Server/Listeners/` (`ListenerAddressTests`, `ListenerValidatorTests`, `ListenerManagerTests`, `SmtpListenerIntegrationTests`, `ServerSettingsListenerConflictTests`; razem 76), E2E `E2ETests_Listeners` (1). `Server/Listeners/ListenerTestDoubles.cs`: `InMemoryListenerStore` (wymuszenie błędu zapisu), `SocketListenerHost` (prawdziwy bind), `FakeLocalAddresses`, `ListenerTestPorts`.
- Wynik po etapie 11a (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 błędów; `Huherko.FakeSmtp.Tests` z filtrem `FullyQualifiedName!~E2E` 839 / 0 / 1 (763 + 76 nowych); E2E (`FullyQualifiedName~E2E`) 71 / 0 / 0 (70 + 1 nowy); `npm run lint` 3 errors / 34 warnings (bez zmian, ClientApp bez zmian). SmtpServer nieuruchamiany (bez zmian w bibliotece).
- Logi: `/mnt/project-files/smtp4dev-etap11/`.

## Listenery IMAP/POP3 i UI (etap 11b)

Szczegóły i uzasadnienia: ADR-031. Pliki: `Server/ImapServer.cs` i `Server/Pop3/Pop3Server.cs` (`IListenerHost`, instancja per listener), `Server/Listeners/ListenerValidator.cs` (IMAP/POP3 dozwolone), `Controllers/AdminListenersController.cs`, ClientApp: `components/listeneradmin.vue`, `ApiClient/ListenersController.ts`, `components/home/home.vue` (zakładka Listeners), `router.ts` (`/listeners`), `components/useraccessrules.vue` (wybór listenera dla `SMTP_LISTENER`).

- Dodatkowe listenery IMAP i POP3 przez to samo API i tę samą transakcję z rollbackiem co SMTP. TLS per listener także dla IMAP (STARTTLS albo implicit TLS na dodatkowym porcie; domyślny IMAP bez TLS jak upstream) i POP3.
- `GET /api/admin/listeners` pokazuje domyślne SMTP/IMAP/POP3 (tylko do odczytu) i dodatkowe ze stanem, punktami nasłuchu i ostatnim błędem.
- Zakładka „Listeners” (tylko Administrator): lista, dodawanie/edycja/usuwanie, „Check” (walidacja + próbny bind), błędy przy polach, komunikat o rollbacku.
- Testy: `Server/Listeners/ImapPop3ListenerIntegrationTests` (6), E2E `E2ETests_Listeners` (+1: IMAP STARTTLS i POP3 TLS na dodatkowych portach), `WebUI/E2ETests_WebUI_Listeners` (1). Harnessy IMAP/POP3 mają `Listeners`.
- Wynik po etapie 11b (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 błędów; `Huherko.FakeSmtp.Tests` z filtrem `FullyQualifiedName!~E2E` 845 / 0 / 1 (839 + 6 nowych); E2E (`FullyQualifiedName~E2E`) 73 / 0 / 0 (71 + 2 nowe); `npm run lint` 3 errors / 34 warnings (bez zmian). SmtpServer i LumiSoft bez zmian.
- Logi i zrzuty: `/mnt/project-files/smtp4dev-etap11b/` (`listeners-list.png`, `listeners-rollback.png`).

## Wdrożenie Windows (etap 12)

Szczegóły i uzasadnienia: ADR-032. Pliki: `Server/Deployment/DeploymentInfo.cs`, `Program.cs` (`RunDeploymentInfoAsync`, logi na stderr), `CommandLineParser.cs` (`--deployment-info`), `deploy/windows/` (`FakeSmtpDeployment.psm1`, `install-service.ps1`, `update-firewall-rules.ps1`, `verify-installation.ps1`, `uninstall-service.ps1`, `README.md`, `PSScriptAnalyzerSettings.psd1`, `tests/`), `.github/workflows/fork-windows-package.yml`.

- `Huherko.FakeSmtp --deployment-info --baseappdatapath=<dir>`: JSON (listenery domyślne + z bazy, URL-e panelu, stan bootstrapu, relay) dla skryptów; bez sekretów.
- Instalator: program do `Program Files\HuherkoFakeSMTP` (ACL bez zapisu dla Users), usługa `HuherkoFakeSMTP` na koncie wirtualnym `NT SERVICE\HuherkoFakeSMTP` (LocalSystem odrzucane), dane w `ProgramData\HuherkoFakeSMTP` z ACL bez dziedziczenia, porty tylko jawnie podane do `appsettings.json` użytkownika, pierwszy administrator z `Read-Host -AsSecureString`/`-AdminCredential` przez stdin `--bootstrap-admin`, zapora (grupa `HuherkoFakeSMTP`, TCP, `-Program`, domyślnie `LocalSubnet`, Any odrzucane), start i weryfikacja. Ponowne uruchomienie = aktualizacja.
- Po zmianie listenerów w panelu: `update-firewall-rules.ps1` (usługa nie zmienia zapory sama); `verify-installation.ps1` zgłasza rozbieżność.
- Tylko PowerShell 7+ (decyzja właściciela 2026-12-04, Windows PowerShell 5.1 nieobsługiwany).
- CI (decyzja nr 5): analiza + Pester w pwsh, `dotnet publish -r win-x64 --self-contained -p:PublishSingleFile=true`, testy integracyjne z exe, zip + SHA256, smoke test instalacji usługi na `windows-latest` (SMTP → IMAP administratora, restart, deinstalacja). **Workflow nie był uruchomiony** (fork bez remote na GitHubie).
- Zweryfikowane w kontenerze Linux: build i testy .NET; cross-publish win-x64 (`Huherko.FakeSmtp.exe` PE32+ 65 MB + `wwwroot`); PSScriptAnalyzer 1.24 z profilem zgodności PowerShell 7 na Windows (0 uwag); Pester 5.9.1 w pwsh 7.7: 85 testów = 70 logiki + 8 integracyjnych z prawdziwym programem (bootstrap przez stdin, brak hasła w plikach, `--deployment-info`, SMTP 220, API 401) + 7 przebiegu `install-service.ps1`/`update-firewall-rules.ps1` w pwsh z prawdziwym programem (atrapy tylko SCM/ACL/zapory). **Niezweryfikowane** (wymaga Windows): SCM (`New-Service`, `Win32_Service.Change`, `sc.exe`), ACL NTFS, `New-NetFirewallRule`, `Get-NetTCPConnection`, `verify-installation.ps1`, `uninstall-service.ps1`. Pokrywa to zadanie `smoke` w CI albo ręczna instalacja wg `deploy/windows/README.md`.
- Wynik po etapie 12 (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 błędów; `Huherko.FakeSmtp.Tests` z filtrem `FullyQualifiedName!~E2E` 864 / 0 / 1 (845 + 19 nowych); E2E (`FullyQualifiedName~E2E`) 73 / 0 / 0 (bez zmian); Pester 85 / 0; PSScriptAnalyzer 0 uwag. ClientApp bez zmian (lint nieuruchamiany).
- Logi: `/mnt/project-files/smtp4dev-etap12/`.

## Audyt, retencja, diagnostyka (etap 14)

Etap 13 (certyfikaty ze Store) pominięty decyzją właściciela 2026-12-04. Szczegóły: ADR-033 (audyt) i ADR-034 (retencja, diagnostyka).

- Tabela `AuditEvents` (migracja `AddAuditLog`), append-only przez triggery SQLite; DELETE tylko przez retencję audytu z bramką `AuditPurgeGate`. Chroni przed kodem aplikacji, nie przed dostępem do pliku bazy; bez łańcucha hashy.
- Audytowane: logowania (Web/IMAP/POP3, z IP), blokady, wylogowanie, hasła (bez wartości), bootstrap, użytkownicy, reguły ACL, listenery, ustawienia (wartości tylko z białej listy, sekrety jako „zmienione”), relay, usunięcia wiadomości (Web, IMAP, POP3 DELE), retencja, eksport audytu.
- Odczyt tylko dla Administratora: `api/admin/audit` (filtry, szczegóły, CSV), zakładka Audit. Diagnostyka: `api/admin/diagnostics` (+ `integrity-check`, `retention/run`), zakładka Diagnostics.
- Retencja w ustawieniach (odstępstwo od ADR-014/015): `MessageRetentionDays`, `MessageRetentionMaxStorageMb`, `MessageRetentionOverflowAction`, `AuditRetentionDays` (365), `RetentionCheckIntervalMinutes`; `NumberOfMessagesToKeep` domyślnie 0 = bez limitu.
- Uwaga dla E2E: zapis ustawień przez `api/server` restartuje serwery, a przeładowanie ustawień jest asynchroniczne; test wysyła pocztę przed zapisem i czeka na nowe wartości.
- Wynik (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 błędów; `FullyQualifiedName!~E2E` 919 / 0 / 1 (866 + 53 nowe); E2E 75 / 0 / 0 (73 + 2); lint ClientApp 3 błędy / 34 ostrzeżenia (jak baseline upstream).
- Logi i zrzuty: `/mnt/project-files/smtp4dev-etap14/`.

## Pełna regresja i dokumentacja (etap 15)

Szczegóły: ADR-035. Pliki: `Huherko.FakeSmtp.Tests/Acl/CrossChannelAclMatrixTests.cs`, `Huherko.FakeSmtp.Tests/SecurityGaps/EnvelopeRecipientsVisibleToUserTests.cs`, `Huherko.FakeSmtp.Tests/TestHelpers/Pop3AclHarness.cs` (parametr `sharedWorld`), `docs/pl/` (9 dokumentów: README, instalacja, konfiguracja, role-i-acl, listenery, relay, audyt, wdrozenie-windows, ograniczenia, raport-bezpieczenstwa). Kod aplikacji bez zmian.

- Regresja (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 błędów; SmtpServer 235 / 6 / 1 (6 środowiskowych IPv6 jak baseline); `FullyQualifiedName!~E2E` 941 / 0 / 1 (919 + 22 nowe); E2E 75 / 0 / 0; Pester 85 / 0; PSScriptAnalyzer 0 uwag; lint 3 / 34 (baseline upstream). LumiSoft i Desktop nieuruchamiane (jak baseline).
- Środowisko kontenera: pwsh z `packages.microsoft.com` (apt), Pester 5.9.1 jako nupkg z `api.nuget.org/v3-flatcontainer` rozpakowany i importowany z `tools/Pester.psd1` (PSGallery i `globalcdn.nuget.org` zablokowane), PSScriptAnalyzer z nupkg GitHub releases jako lokalne repo PSResource.
- Test przekrojowy: jeden świat, każdy typ reguły; Web/IMAP/POP3/SignalR dają ten sam zakres; IDOR na 8 endpointach dla każdej pary; mutacja `SENDER_DOMAIN` wykryta.
- Logi: `/mnt/project-files/smtp4dev-etap15/`.

## Otwarte sprawy bezpieczeństwa po etapie 15

Decyzja właściciela 2026-12-04: najpierw O1–O8 z `docs/pl/raport-bezpieczenstwa.md`, potem etap 16. Kolejność: O1+O4, O8, O7, O3, O5, O2, O6 (dokumentacja). Każdy podetap = osobny lokalny commit, ADR, testy; logi w `/mnt/project-files/smtp4dev-etap15b/`.

### O1 + O4: ukrycie BCC i podatne zależności (ADR-037)

- `AppUser.CanViewAllRecipients` (domyślnie wyłączone, audytowane, unieważnia sesje), `Message.HeaderRecipients` (`,a,b,` z To/Cc), migracja `AddRecipientVisibility`, `HeaderRecipientsBackfill` przy starcie, `AccessPrincipal.CanViewAllRecipients`/`OwnRecipientAddresses`, `Server/Acl/RecipientVisibility.cs`, filtr w `MessagesController` (lista, `/new`, widok, wyszukiwanie, sortowanie), checkbox w `useradmin.vue`.
- MailKit/MimeKit 4.18.2, AngleSharp 1.11.0 (bezpośrednio), Pkcs 10.0.13 przechodnio; brak podatnych pakietów.
- Wynik (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): build 0 błędów; SmtpServer 235 / 6 / 1 (jak baseline); `FullyQualifiedName!~E2E` 953 / 0 / 1 (941 + 12 nowe); E2E 75 / 0 / 0; lint 3 / 34 (baseline).

### O8: wylogowanie unieważnia sesję (ADR-038)

- `DbModel/WebSession`, migracja `AddWebSessions`, `Server/Identity/WebSessionService.cs`, claim `fakesmtp:sid`, walidacja w `AppCookieEvents`, `Login`/`Logout` w `AccountController`. Stare cookie bez `sid` = ponowne logowanie po aktualizacji.
- Wynik (Release): `FullyQualifiedName!~E2E` 957 / 0 / 1 (953 + 4); E2E 75 / 0 / 0 (test wylogowania rozszerzony o kopię cookie i drugą sesję).

### O7: odzyskanie dostępu administratora (ADR-039)

- `--reset-admin-password --admin-user <login>` (hasło ze stdin), `Server/Identity/AdminRecoveryService.cs`, `AdminRecoveryCli.cs`, `Program.RunAdminCliAsync` (wspólne z bootstrapem), audyt `user.admin_recovered`.
- Wynik (Release): `FullyQualifiedName!~E2E` 965 / 0 / 1 (957 + 8); E2E 75 / 0 / 0; smoke CLI na zbudowanym programie.

### O3: SMTP AUTH kontami z bazy (ADR-040)

- `Server/SmtpAuth/SmtpPasswordAuthenticator.cs` (konto z bazy decyduje samo; `Users` tylko dla loginów spoza bazy, ostrzeżenie w diagnostyce), poprawka podwójnej walidacji w `smtpserver/Rnwood.SmtpServer/ServerOptions.cs`.
- Wynik (Release): SmtpServer 237 / 6 / 1 (+2); `FullyQualifiedName!~E2E` 973 / 0 / 1 (965 + 8); E2E 74 / 1 / 0, jedyny błąd to timeout UI `E2ETests_WebUI_SearchMessages.SearchResetsPagination`, po powtórzeniu zielony (niezwiązany ze zmianą).

### O5: ostrzeżenie o IMAP/POP3 bez TLS (ADR-041)

- `Server/Listeners/PlaintextMailListenerCheck.cs`, ostrzeżenie w `DiagnosticsService` (stan listenerów) i w logu startu `ImapServer`/`Pop3Server`. Domyślne ustawienia bez zmian.
- Testy: `Server/Listeners/PlaintextMailListenerCheckTests` (13).
- Wynik (Release): `FullyQualifiedName!~E2E` 986 / 0 / 1 (973 + 13); E2E 75 / 0 / 0.

### O2: tokeny API (ADR-042)

- `Server/Identity/ApiTokenService.cs` (format, SHA-256, ważność, limit, audyt), `ApiTokenAuthenticationHandler.cs`, schemat domyślny `fakesmtp` (policy scheme: Bearer → token, inaczej cookie), polityki `InteractiveUser`/`InteractiveAdmin`, `Controllers/ApiTokensController.cs` (`api/account/tokens`, `api/admin/users/{id}/tokens`), kanał audytu `API`, UI `apitokens.vue` (menu i Users).
- `AdminUsersController` i `AdminAccessRulesController` tylko z sesji przeglądarki (`InteractiveAdmin`).
- Wynik (Release): `FullyQualifiedName!~E2E` 1000 / 0 / 1 (986 + 14); E2E 77 / 0 / 0 (+2); lint 3 / 34.

### O6: weryfikacja na Windows, tylko dokumentacja (ADR-043)

- `docs/pl/windows-test-reczny.md` (lista testu ręcznego), odnośniki w `wdrozenie-windows.md`, `README.md` i raporcie. Bez zmian w kodzie i skryptach. O6 zostaje otwarte do scalenia etapu 12b i zielonego `smoke` albo ręcznego przejścia listy.

## Poprawka instalacji usługi Windows (etap 12b)

Szczegóły: ADR-036. Pierwszy przebieg CI na prawdziwym Windows (run 47401590902) padł w `smoke`: `Win32_Service.Change = 22` przy ustawianiu konta `NT SERVICE\HuherkoFakeSMTP` (WMI przekazuje puste hasło zamiast NULL, którego SCM wymaga dla kont wirtualnych i gMSA).

- Zmiany tylko w `deploy/windows/` (moduł, `install-service.ps1`, `uninstall-service.ps1`, `verify-installation.ps1`, testy) i w kroku diagnostycznym workflow: konto wirtualne/gMSA przez `sc.exe config obj=` bez hasła, kontrola konta po zmianie, rejestracja źródła dziennika zdarzeń `smtp4dev`, czekanie na koniec procesu przy stop/deinstalacji i na usunięcie wpisu z SCM, `verify-installation.ps1` czeka na otwarcie portów po starcie (`-StartupTimeoutSeconds`, domyślnie 60).
- Zweryfikowane w kontenerze: Pester 99 / 0 (85 + 14: atrapa SCM zgodna z dokumentacją i logiem CI), PSScriptAnalyzer 0 uwag, odtworzenie kroków aplikacyjnych smoke testu z prawdziwym programem (bootstrap stdin, SMTP → IMAP administratora EXISTS=1, 3 reguły zapory, API 401). **Niezweryfikowane bez Windows:** SCM, `sc.exe`, ACL NTFS, zapora, dziennik zdarzeń; potwierdzi to ponowny przebieg workflow na GitHubie.
- 2026-12-05: CIM przez funkcje pomocnicze (testy działają też na Windows); decyzja właściciela: IMAP i POP3 domyślnie wyłączone w instalatorze (`-EnableImap`/`-EnablePop3`). Pester 107 / 0, PSScriptAnalyzer 0 uwag.
- 2026-12-05 (run na 84aac549): usługa, konto i bootstrap przeszły na Windows; padła synchronizacja zapory, bo pusta lista reguł z funkcji zamieniała się w `$null` (`-Existing` obowiązkowy). Poprawka `@(...)` + testy Pester (110). Przy okazji ACL plików w katalogu danych ustawiane tylko w sekcji DACL (pliki bazy tworzone przez usługę mają właściciela `NT SERVICE\HuherkoFakeSMTP`, a `Set-Acl` zapisuje też właściciela).
- **2026-12-05: zadanie `smoke` na prawdziwym Windows Server 2025 zielone** (run 47498374961, commit 98bd2d1): instalacja domyślna (tylko SMTP), aktualizacja z `-EnableImap`, SMTP → IMAP administratora, restart, `update-firewall-rules.ps1`, deinstalacja z `-RemoveData`. Test `Get-FakeSmtpSid` (fallback `sc.exe showsid`) nie jest już pomijany na Windows: tłumaczenie przez LSA wydzielone do `ConvertTo-FakeSmtpSidFromAccountName`, które test podmienia.
- Logi: `/mnt/project-files/smtp4dev-etap12b/`.

## Etap 16: branding Huherko FakeSMTP (ADR-044)

- Decyzja właściciela 2026-12-05: nazwa „Huherko FakeSMTP”, nowe logo SVG, kolory bez zmian.
- `ClientApp/src/branding.ts`, `Server/ProductBranding.cs`, `ClientApp/public/logo.svg`, `logo-dark.svg`, `favicon.svg` (logo PNG smtp4dev usunięte), `components/aboutdialog.vue` (okno About z pełnym `LICENSE.md`), stopka atrybucji na stronie logowania, nota na `/setup`, `LICENSE.md` w wyjściu budowania/publikacji, paczka `huherko-fakesmtp-win-x64-<wersja>.zip`, kontrola `LICENSE.md` w `smoke`.
- Nazwy techniczne (usługa, Event Log, katalog danych, cookie, exe, namespace) bez zmian.
- Wynik (Release, `FAKESMTP_E2E_ARGS=--disableipv6`): `FullyQualifiedName!~E2E` 1006 / 0 / 1; E2E 79 / 0 / 0 (77 + 2 nowe); lint 3 / 34 (baseline). Logi i zrzuty: `/mnt/project-files/smtp4dev-etap16/`.

## Zmiana nazw technicznych na Huherko FakeSMTP (ADR-045)

- Polecenie właściciela 2026-12-05: usunąć smtp4dev z nazw plików, usług, katalogów i kodu, zostawić tylko to, czego wymaga licencja; README opisuje naszą wersję.
- Projekty i namespace `Huherko.FakeSmtp*`, solution `HuherkoFakeSmtp.sln`, usługa i katalogi `HuherkoFakeSMTP`, moduł `FakeSmtpDeployment.psm1`, zmienne `FAKESMTP_*`, cookie/claimy/tokeny `fakesmtp`. Usunięta infrastruktura upstream (Azure Pipelines, CLA, WinGet, FUNDING, przykład OAuth2, angielskie dokumenty o dystrybucji upstream). README i CONTRIBUTING po polsku.
- Wyniki i logi: `/mnt/project-files/smtp4dev-etap17/`.

## .NET 11 i instalator MSI (ADR-046)

- Decyzje właściciela 2026-12-05: przejście na .NET 11 zależny od frameworka; MSI nie instaluje komponentów, tylko je sprawdza i blokuje kreator; hasło administratora wpisuje administrator (pole maskowane / `ADMIN_PASSWORD`).
- `deploy/windows/msi/`: `Package.wxs`, `Ui.wxs`, akcje DTF `CustomActions/` (+ `CustomActions.Tests`, xUnit), `build-msi.ps1`, test Windows `tests/Invoke-MsiSmokeTest.ps1`. CI: zadania `msi` i `msi-test`, MSI + `.sha256` w wydaniu.
- Skrypty: kody wyjścia 10/11/12, `-AdminPasswordFromStdin`, parametry z poprzedniej instalacji. Dokumentacja: `docs/pl/instalator-msi.md`.

## Certyfikat TLS w panelu administratora (ADR-047)

- Polecenie właściciela 2026-12-06: łatwa zmiana pliku PFX z panelu administracyjnego.
- `Server/Tls/` (`ManagedTlsCertificateService`, modele), `Controllers/AdminTlsCertificateController.cs`, `ServerOptions:TlsManagedCertificate` (pierwszeństwo w `CertificateHelper`), zakładka `tlscertificate.vue`, audyt `settings.tls_certificate.*`; instalator czyści ustawienie przy nowym PFX (`Get-FakeSmtpTlsSetting`); smoke test CI: wgranie przez API, STARTTLS z nowym certyfikatem, zastąpienie przez instalator.
- Testy: `Server/Tls/*Tests.cs` (38), `E2E/E2ETests_TlsCertificate.cs` (2), `E2E/WebUI/E2ETests_WebUI_TlsCertificate.cs` (1), Pester 163. Dokumentacja `docs/pl/certyfikat-tls.md`. Logi i zrzuty: `/mnt/project-files/tls-certyfikat-panel/`.

## Reguły relay administratora (ADR-048)

- Polecenie właściciela 2026-12-06: po włączeniu relay administrator sam definiuje reguły przekierowań w panelu; bez reguł nic nie wychodzi; warunki: adres/domena nadawcy i odbiorcy, IP i nazwa serwera wysyłającego, serwer pośredni; doprecyzowanie: adres docelowy (serwer, IP albo DNS) też ustawia administrator.
- `DbModel/RelayRule.cs` (`RelayRules`, `RelayRuleConditions`, migracja `AddRelayRules`), `Server/Relay/` (`RelayRuleValueNormalizer`, `RelayMessageFacts` z parserem `Received`, `RelayRuleEngine`, `EfRelayRuleProvider`, `RelayRuleAdministrationService`), `Controllers/AdminRelayRulesController.cs` (`api/admin/relay-rules`, `InteractiveAdmin`), `FakeSmtpServer.TryRelayMessage`/`Send` przez reguły i serwer z reguły, zakładka `relayrules.vue` (`#/relay-rules`), audyt `settings.relay.rules_replaced`. `AutomaticEmails`/`AutomaticRelayExpression` ignorowane (ostrzeżenie przy starcie), usunięte z ustawień w UI.
- Testy: `Relay/RelayRuleEngineTests.cs`, `Relay/RelayRuleAdministrationServiceTests.cs`, rozszerzone `Relay/ExternalRelayTests.cs`, `E2E/E2ETests_RelayRules.cs`, `E2E/E2ETests_ExternalRelay.cs` (bez reguł nic nie wychodzi), `E2E/WebUI/E2ETests_WebUI_RelayRules.cs`. Dokumentacja `docs/pl/relay.md`. Logi i zrzuty: `/mnt/project-files/relay-reguly/`.

## Funkcje przejęte z upstream smtp4dev (ADR-049)

- Polecenie właściciela 2026-12-06 („wprowadźmy to”) do raportu przeglądu upstream: pięć punktów w kolejności Reply-To (issue #2158), zaznaczanie wielu z hurtowym usuwaniem i relay (PR #2114), wyłączanie odwracania kolorów w trybie ciemnym (#2156), własne nagłówki i surowy EML w API (PR #2103), import do folderu (PR #2104). Kod własny.
- `ClientApp/src/components/utils/replyAddressing.ts`, `messagelist.vue` (kolumna wyboru, `Delete (N)`, `Relay (N)…`, import do bieżącego folderu), `messageview.vue` + `main.ts` + `site.css` (przełącznik kolorów), `ApiModel/BulkMessageOperations.cs`, `MessagesController` (`bulk/delete`, `bulk/relay`, `send/raw`, `header=`, `folderName`), `Server/Sending/OutgoingHeaderPolicy.cs`, `FakeSmtpServer.SendRaw`/`PlanManualSend`, `ClientOptions.InvertPreviewInDarkMode`, audyt `message.imported`.
- Testy: `Sending/RawSendAndCustomHeadersTests.cs`, `Controllers/BulkMessageOperationsTests.cs`, `Controllers/ImportToFolderTests.cs`, E2E `E2ETests_SendImportBulk.cs`, `WebUI/E2ETests_WebUI_UpstreamPorts.cs`. Dokumentacja `docs/pl/funkcje-z-upstream.md`. Logi i zrzuty: `/mnt/project-files/upstream-funkcje/`.

## Następne zadanie (dokładnie jedno)

**Końcowa regresja i wydanie** (decyzja właściciela): wszystkie etapy 0–16 zrobione (13 pominięty). Do ustalenia z właścicielem: wypchnięcie etapu 16, pierwszy tag `fork-v*` (paczka Windows z CI) i ewentualny ręczny test na Windows według `docs/pl/windows-test-reczny.md`.
