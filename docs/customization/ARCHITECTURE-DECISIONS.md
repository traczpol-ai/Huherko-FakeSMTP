# ARCHITECTURE-DECISIONS — dostosowanie smtp4dev

Rejestr decyzji architektonicznych (ADR). Status: **Proponowana** do czasu akceptacji przez właściciela projektu. Każda decyzja ma minimalizować rozjazd z upstream.

---

## ADR-001: Fork inkrementalny zamiast przepisywania

**Status:** Zaakceptowana (wymóg właściciela)
**Kontekst:** smtp4dev ma działające SMTP, IMAP, POP3, Web UI, MIME, TLS, API, EF Core i testy.
**Decyzja:** Rozwijamy na gałęzi `feature/multi-user-access-control` w forku; remote `upstream` → `https://github.com/rnwood/smtp4dev`. Nie zmieniamy nazw solution/namespace/projektów (`Rnwood.Smtp4dev.*`) aż do etapu brandingu.
**Konsekwencje:** Nowy kod w nowych plikach/katalogach (`Server/Access/`, `Server/Identity/`, `Server/Listeners/`, `Server/Audit/`, `deploy/windows/`), w istniejących plikach jak najmniejsze punkty wpięcia.

## ADR-002: Użytkownicy i hasła w bazie danych, hashowanie `PasswordHasher<T>`

**Status:** Zaakceptowana, zrealizowana w etapie 3a (szczegóły w ADR-017).
**Kontekst:** Dziś `ServerOptions.Users` (appsettings) przechowuje hasła plaintext; porównanie `==`; API ujawnia hasła.
**Decyzja:** Encja `AppUser` (Id, UserName, NormalizedUserName, PasswordHash, RoleId → `Role`, IsEnabled, CanMarkMessagesRead, CanDeleteMessages, MustChangePassword, SecurityStamp, CreatedAt, LastLoginAt, FailedLoginCount, LockoutEnd) w istniejącym `Smtp4devDbContext`. Hashowanie przez `Microsoft.AspNetCore.Identity.PasswordHasher<AppUser>` (PBKDF2, format v3, część shared framework ASP.NET Core) — **bez** pełnego ASP.NET Core Identity (`IdentityDbContext`), aby nie przebudowywać kontekstu i migracji upstream.
**Alternatywa odrzucona:** pełne Identity + `IdentityDbContext` — duża zmiana bazowego DbContext, kolizje przy merge z upstream.
**Konsekwencje:** `ServerOptions.Users` pozostaje jako tryb zgodności (legacy), domyślnie ignorowany gdy istnieje co najmniej jeden użytkownik DB; opcjonalny jednorazowy import z hashowaniem.

## ADR-003: Uwierzytelnianie Web — cookie + polityki ról

**Status:** Zaakceptowana, zrealizowana w etapie 3c bez Basic Auth (szczegóły w ADR-019; automatyzacja przez token API wg decyzji właściciela nr 4).
**Decyzja:** Schemat domyślny Cookie (`HttpOnly`, `SameSite=Strict`, `Secure` gdy HTTPS), strona logowania w SPA, endpointy `/api/account/login|logout|me|change-password`. Basic Auth zachowany jako opcjonalny drugi schemat tylko dla API/automatyzacji (walidowany przez DB + hash). `FallbackPolicy = RequireAuthenticatedUser` zawsze (usunięcie zależności od `WebAuthenticationRequired`, flaga zostaje dla kompatybilności, ale ignorowana w trybie multi-user). Polityki: `AdminOnly`, `AuthenticatedUser`. Antiforgery dla żądań zmieniających stan (nagłówek z tokenem). SignalR hub objęty autoryzacją.
**Konsekwencje:** E2E Web UI upstream wymagają logowania testowego użytkownika — helper w `Rnwood.Smtp4dev.Tests/E2E`.

## ADR-004: Bootstrap pierwszego administratora

**Status:** Zaakceptowana, zrealizowana w etapie 3b (szczegóły realizacji w ADR-018).
**Decyzja:**
1. CLI: `Rnwood.Smtp4dev --bootstrap-admin --admin-user <login>`; hasło czytane ze **stdin** (bez echa, gdy terminal), nigdy z argumentu ani zmiennej środowiskowej. Skrypt `install-service.ps1` przekazuje hasło z `Read-Host -AsSecureString` przez stdin procesu potomnego.
2. Web: `/setup` dostępny tylko gdy w DB nie ma administratora **i** (żądanie z loopback **lub** poprawny jednorazowy token). Token generowany przy starcie bez admina, zapisywany do pliku z ACL tylko dla konta usługi/Administrators, ważny do pierwszego użycia.
3. Po utworzeniu admina zapis `SystemState.BootstrapCompleted = true` (DB) → endpoint `/setup` zwraca 404 na stałe; token kasowany.
4. Polityka haseł: min. długość 12, odrzucenie haseł z listy trywialnych; brak domyślnego hasła.
**Ryzyko:** reverse proxy może sprawić, że żądanie zdalne wygląda na loopback — sprawdzamy `Connection.RemoteIpAddress` bez `ForwardedHeaders` dla `/setup`.

## ADR-005: Centralny `MessageAccessService` jako filtr `IQueryable`

**Decyzja:** Interfejs:
```csharp
public interface IMessageAccessService {
    Expression<Func<Message,bool>> GetScopePredicate(AccessPrincipal principal);
    IQueryable<Message> ApplyScope(IQueryable<Message> query, AccessPrincipal principal);
    Task<Message> GetAuthorizedMessageAsync(Guid id, AccessPrincipal principal, bool tracked = false);
}
```
`AccessPrincipal` = (UserId, Role, ładowane reguły) — budowany z `ClaimsPrincipal` (Web) lub z sesji IMAP/POP3. Predykat tłumaczony przez EF na SQL (LinqKit `PredicateBuilder` — pakiet już obecny w projekcie). Administrator → predykat `true`. Brak reguł → `false` (deny by default).
**Punkt wpięcia:** `IMessagesRepository` dostaje przeciążenia przyjmujące `AccessPrincipal`; stare metody bez principal pozostają dla wewnętrznych procesów (odbiór SMTP, retencja), ale kontrolery/IMAP/POP3 nie mogą ich używać — wymuszone testem architektonicznym (refleksja/grep w teście) lub analizatorem.
**Brak dostępu do wiadomości po ID → 404** (nie ujawniamy istnienia).
**Kolejność zapytań:** `scope → mailbox/folder (dla Admin) → search → sort → paging`. Liczniki (`RowCount`, unread) liczone po scope.

## ADR-006: Model reguł dostępu

**Decyzja:** Tabele `AccessRuleGroup` (Id, UserId, Operator = OR|AND, ParentGroupId nullable) i `AccessRule` (Id, GroupId, Type, Value, IsEnabled). Typy: `RECIPIENT_EMAIL`, `ENVELOPE_SENDER`, `HEADER_FROM`, `SENDER_DOMAIN`, `SOURCE_IP`, `SOURCE_IP_SUBNET`, `SMTP_LISTENER`. W v1 każdy użytkownik ma jedną grupę główną z operatorem OR; UI nie pokazuje AND.
**Wzorce wartości:** v1 = dopasowanie dokładne, case-insensitive dla adresów/domen (znormalizowane do lower-case przy zapisie); `SENDER_DOMAIN` dopasowuje domenę envelope **lub** nagłówka From (potwierdzone przez właściciela 2026-12-03). Wildcardy/regex — świadomie pominięte w v1 (nie tłumaczą się dobrze na SQL i grożą ReDoS).
**Konsekwencje:** Reguły są niezależne od upstreamowych „Mailboxes” (routing). Mailboxy zostają jako mechanizm organizacji dla Admina i dla zgodności.

## ADR-007: Denormalizacja danych envelope/sesji na wiadomości

**Kontekst:** `Message.To` to string „a, b”; IP klienta tylko w `Session` (która jest przycinana i ma `OnDelete(SetNull)`); brak listenera.
**Decyzja:** Nowe kolumny `Message`: `EnvelopeFrom` (norm.), `EnvelopeFromDomain`, `HeaderFrom`, `HeaderFromDomain`, `MessageIdHeader`, `ClientAddress` (tekst znormalizowany), `ClientAddressBytes` (BLOB 16 B, IPv4 jako IPv4-mapped) , `ListenerId`/`LocalPort`, `AuthenticatedUser`. Tabela `MessageRecipient` (MessageId, Address, Domain, IsDelivered, Kind = EnvelopeRcpt|HeaderTo|HeaderCc). Indeksy pod reguły ACL. Migracja z backfillem: z `To`/`DeliveredTo`/`From`/`Data` i z istniejącej `Session` (jeśli jeszcze jest).
**SOURCE_IP_SUBNET w SQLite:** porównanie zakresu na `ClientAddressBytes` (`BETWEEN start AND end` na 16-bajtowym BLOB — SQLite porównuje BLOB leksykograficznie `memcmp`, więc zakres CIDR działa w SQL).

## ADR-008: Kopie wiadomości per mailbox vs ACL

**Kontekst:** Upstream tworzy osobny wiersz `Message` dla każdego dopasowanego mailboxa (z różnym `DeliveredTo`).
**Decyzja:** Nie zmieniamy tego zachowania. ACL działa na wszystkich wierszach; User może zobaczyć „duplikaty” tylko jeśli Admin skonfigurował wiele mailboxów. Zalecana konfiguracja wdrożenia: jeden mailbox `Default` łapiący wszystko (`Recipients="*"`), a izolacja przez ACL. Widok User nie pokazuje wyboru mailboxa (zawsze widok „wszystko w moim zakresie”, folder INBOX).

## ADR-009: IMAP i POP3 — wirtualna skrzynka na bazie ACL

**Decyzja:** Login IMAP/POP3 weryfikowany przez `IUserCredentialService` (DB + hash, lockout). Dla User: folder INBOX = `ApplyScope(all messages)`; UID nadal globalne `Message.ImapUid` (rosnące — spełnia wymóg monotoniczności IMAP; dziury w numeracji są dozwolone). Operacje modyfikujące (APPEND, CREATE/RENAME/DELETE folderów, COPY/MOVE) — dla User wyłączone w v1 (`NO [NOACCESS]`). `STORE \Seen` tylko z `CanMarkMessagesRead`, `STORE \Deleted` + `EXPUNGE` (i POP3 `DELE`) tylko z `CanDeleteMessages` (decyzja właściciela 2026-12-03, patrz „Rozstrzygnięte pytania”). Admin zachowuje dotychczasowe zachowanie mailboxów.
FETCH/SEARCH: zawsze przez scope (naprawia obecne pobieranie po ID z `GetAllMessages()`).
POP3: realna weryfikacja hasła w `PassCommand`; `Pop3DeleteEnabled=false` → DELE zwraca `+OK` ale nie kasuje (lub `-ERR`, do decyzji; rekomendacja: `-ERR deletion disabled`, by klient nie myślał, że usunął).
Anonymous IMAP/POP3: OFF; opcja włączenia tylko dla Admina i tylko gdy jawnie skonfigurowane.

## ADR-010: Listenery jako encje + `ListenerManager`

**Decyzja:** Encja `Listener` (Id, Name, Protocol SMTP|IMAP|POP3, BindAddress, Port, Enabled, TlsMode, CertificateThumbprint?, CreatedAt, UpdatedAt). Przy pierwszym starcie seed z `ServerOptions.Port/ImapPort/Pop3Port/BindAddress/TlsMode` (zachowanie upstream bez zmian, gdy tabela pusta). `ListenerManager` (singleton) trzyma słownik instancji per listener; dla SMTP tworzy wiele `Rnwood.SmtpServer.SmtpServer`, dla IMAP rozszerza listę `IPBindInfo` (LumiSoft obsługuje wiele bindingów), dla POP3 wiele `TcpListener`.
Zmiana: `validate → start nowego (bind test) → stop starego → persist`; przy zmianie samego adresu na tym samym porcie, gdy bind koliduje: `stop starego → start nowego → (błąd) restart starego`. Status: Running/Stopped/Failed + ostatni błąd.
**Ryzyko:** Najbardziej inwazyjna zmiana w `Smtp4devServer`, `ImapServer`, `Pop3Server` — dlatego etap 11, po stabilizacji ACL.

## ADR-011: Bezpieczne renderowanie HTML

**Decyzja:** (1) `<iframe sandbox="">` (bez `allow-scripts`, bez `allow-same-origin`); (2) nagłówek CSP na odpowiedziach `/api/messages/{id}/html` i `/part/*/content` dla `text/html`: `default-src 'none'; img-src 'self' data:; style-src 'unsafe-inline'; frame-src 'none'; form-action 'none'`; (3) sanitizacja po stronie serwera (HtmlAgilityPack już w projekcie) jako druga warstwa — usuwanie `script`, `iframe`, `object`, `embed`, `form`, atrybutów `on*`, `url()` z zewnętrznymi schematami w CSS; (4) przełącznik „Disable sanitization” i `DisableMessageSanitisation` tylko dla Admin; (5) `Content-Disposition: attachment` + `X-Content-Type-Options: nosniff` dla pobierania załączników.

## ADR-012: Relay/compose/forward — ograniczone, nie usunięte

**Decyzja:** Nowe `RelayOptions.Enabled` (domyślnie `false`) sprawdzane w `Smtp4devServer.TryRelayMessage`, w fabryce `Func<RelayOptions, SmtpClient>` i w `Send/Reply/Relay`. Endpointy z `[Authorize(Policy="AdminOnly")]`. UI ukrywa przyciski dla User. Auto-relay ignorowany przy `Enabled=false`. Kod upstream pozostaje — łatwy merge.

## ADR-013: Audit Log w DB

**Decyzja:** Encja `AuditEvent` (Id, Timestamp UTC, ActorUserId, ActorName, SourceIp, Action, TargetType, TargetId, Outcome, DetailsJson). `IAuditService.Record(...)` z białą listą pól szczegółów — brak możliwości zapisania hasła (typy DTO bez pól hasła). Retencja audytu osobna od wiadomości.

## ADR-014: Retencja

**Decyzja:** `RetentionPolicy` (Mode: KeepForever|Days, Days, MaxStorageBytes?, OverflowAction: WarnOnly|DeleteOldest). `NumberOfMessagesToKeep` z upstream: w naszej dystrybucji domyślnie `0` = bez limitu (wymaga małej zmiany w `TrimMessages`, by 0 oznaczało „wyłączone”) — dziś domyślne 100 kasuje dane. Zadanie retencji w tle (`IHostedService`) + audyt każdego przebiegu.

## ADR-015: Konfiguracja — źródła i priorytety

**Kontekst:** Upstream: `appsettings.json` (domyślne) + edytowalny plik użytkownika (`HostingEnvironmentHelper.GetEditableSettingsFilePath`) + env + CLI; `IOptionsMonitor` przeładowuje na żywo; `LockSettings`.
**Decyzja:** Ustawienia „operacyjne” (porty seed, ścieżka DB, Urls) zostają w mechanizmie upstream. Dane bezpieczeństwa (użytkownicy, reguły, listenery, polityki relay/retencji) — w DB, zarządzane przez Admin API, audytowane. Domyślne bezpieczne wartości ustawiamy w osobnym pliku `appsettings.Secure.json`/profilu dystrybucji, a nie przez zmianę domyślnych upstream (minimalizacja konfliktów).

## ADR-016: Testy

**Decyzja:** xUnit (jak upstream) w istniejącym `Rnwood.Smtp4dev.Tests`, nowe katalogi `Access/`, `Identity/`, `Listeners/`. Macierz ACL testowana na SQLite in-memory (prawdziwe tłumaczenie SQL, nie EF InMemory). E2E (Playwright) rozszerzone o login. Pełna regresja na końcu milestone.

## Rozstrzygnięte pytania właściciela (2026-12-03)

1. **Oznaczanie jako przeczytane i usuwanie przez User:** dozwolone wyłącznie w zakresie użytkownika (ACL) i tylko, gdy administrator nada mu to uprawnienie. Model: flagi `AppUser.CanMarkMessagesRead` i `AppUser.CanDeleteMessages`, domyślnie `false` (etap 3a). Egzekwowanie w Web/API/IMAP/POP3 w etapach ACL; bez flagi operacja zwraca 403 (Web/API), `NO [NOPERM]` (IMAP), `-ERR` (POP3). Zastępuje rekomendację „oznaczanie TAK, usuwanie NIE” z ADR-009.
2. **`IsUnread`:** zostaje globalne dla wiadomości (jak upstream). Brak tabeli stanu per użytkownik.
3. **`SENDER_DOMAIN`:** dopasowanie do domeny z koperty (`EnvelopeFromDomain`) **lub** z nagłówka From (`HeaderFromDomain`), OR. Potwierdza ADR-006.
4. **API dla automatyzacji:** przez token API. Model w etapie 3a: encja `ApiToken` (UserId, Name, TokenPrefix, TokenHash = SHA-256, CreatedAt, ExpiresAt, LastUsedAt, RevokedAt); token działa w imieniu użytkownika, z jego rolą, uprawnieniami i zakresem ACL; sam token nigdy nie jest zapisywany. Wydawanie, unieważnianie i schemat uwierzytelniania `Authorization: Bearer` w późniejszym etapie. Basic Auth z ADR-003 nie jest wymagany.
5. **Dystrybucja:** self-contained `win-x64` budowany przez CI w oparciu o pipeline upstream (pojedynczy katalog z plikiem wykonywalnym, bez wymogu zainstalowanego .NET).

## ADR-017: Role jako tabela ze stałymi identyfikatorami (etap 3a)

**Decyzja:** Tabela `Roles` (Id, Name, NormalizedName, Description, IsSystem) seedowana migracją: `1 = Administrator`, `2 = User` (`ValueGeneratedNever`, stałe `Role.AdministratorId`/`Role.UserId`). `AppUser.RoleId` → FK `RESTRICT` (nie da się usunąć roli w użyciu), jedna rola na użytkownika. Uprawnienia szczegółowe nadawane przez administratora są flagami na `AppUser`, nie osobnymi rolami, bo dotyczą pojedynczych użytkowników.
**Hasher:** `Server/Identity/AppPasswordHasher` opakowuje `PasswordHasher<AppUser>` (format Identity v3, PBKDF2-HMAC-SHA512, sól 128 bit). Puste hasło jest odrzucane, każda zmiana hasła zmienia `SecurityStamp`, hash starszego formatu jest przeliczany przy udanej weryfikacji (`SuccessRehashed`), uszkodzony hash = błędne hasło (bez wyjątku). Polityka haseł (min. 12 znaków) należy do etapu 3b.
**Konfiguracja EF:** osobny plik `Data/IdentityModelConfiguration.cs`, w `Smtp4devDbContext` jedna linia wpięcia i trzy `DbSet` (ADR-001).

## ADR-018: Realizacja bootstrapu administratora (etap 3b)

**Stan:** tabela `SystemState` (jeden wiersz `Id = 1`, seed migracją `AddSystemStateBootstrap`): `BootstrapCompleted`, `BootstrapCompletedAt`, `BootstrapCompletedVia` (`cli`/`web`). Bootstrap jest otwarty, gdy flaga jest `false` **i** w bazie nie ma użytkownika z rolą Administrator. Flaga raz ustawiona zamyka bootstrap na stałe, także po usunięciu administratora (odzyskanie dostępu to osobny, przyszły mechanizm).
**Wspólna logika:** `Server/Identity/AdminBootstrapService` dla CLI i web. Tworzenie w transakcji (Microsoft.Data.Sqlite: `BEGIN IMMEDIATE`) + semafor w procesie; ponowne sprawdzenie stanu wewnątrz transakcji, więc równoległe próby dają dokładnie jednego administratora. Login: 1–64 znaki, litery, cyfry, `. _ - @`.
**Polityka haseł:** `Server/Identity/PasswordPolicy` — min. 12, maks. 256 znaków, bez spacji na brzegach i znaków sterujących, odrzucenie listy haseł trywialnych, haseł z 1–2 powtarzanych znaków, prostych sekwencji i haseł zawierających login. Komunikaty nigdy nie zawierają hasła.
**CLI:** `smtp4dev --bootstrap-admin --admin-user <login>`; buduje host (ta sama baza i katalog danych co usługa), nie uruchamia serwerów. Hasło i potwierdzenie tylko ze stdin: interaktywnie bez echa, przy przekierowanym stdin dwie linie. Argumenty `--admin-pass*`/`--password*` odrzucane przed parsowaniem (żeby wartość nie trafiła do komunikatu o nieznanym argumencie). Baza w pamięci odrzucana. Kody wyjścia: 0 utworzono, 1 błędne dane, 2 bootstrap zamknięty, 64 błąd użycia.
**Web `/setup`:** strona serwerowa (`Controllers/SetupController`, `[AllowAnonymous]`, poza Swaggerem), niezależna od SPA i logowania. Gdy bootstrap zamknięty: 404 dla GET i POST. Konto tworzy tylko żądanie lokalne albo z poprawnym tokenem, w pozostałych przypadkach 403. „Lokalne” = `RemoteIpAddress` loopback (także IPv4-mapped), **brak** nagłówków `X-Forwarded-For`/`X-Forwarded-Host`/`Forwarded`/`X-Real-IP` (reverse proxy na tym samym hoście = zdalne) **i** nagłówek `Host` równy `localhost` lub IP loopback (ochrona przed DNS rebinding). Formularz chroniony antiforgery (cookie `smtp4dev.antiforgery`, `SameSite=Strict`), bo bez tego obca strona otwarta w przeglądarce administratora mogłaby wysłać POST na `localhost` i założyć konto z własnym hasłem. Nagłówki: `Cache-Control: no-store`, CSP `default-src 'none'`, `frame-ancestors 'none'`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer`.
**Token:** `Server/Identity/BootstrapTokenStore` — 32 bajty CSPRNG (base64url), przy starcie bez administratora zapisywany do `<katalog danych>/bootstrap-token.txt` (Unix `0600`; Windows ACL bez dziedziczenia: bieżące konto, SYSTEM, Administrators). W pamięci tylko SHA-256, porównanie w czasie stałym. Token podaje się w polu formularza, nie w URL (nie trafia do logów żądań ani `Referer`). Log zawiera tylko ścieżkę pliku. Po utworzeniu administratora (dowolnym kanałem) token jest unieważniany, a plik kasowany; przy starcie z zamkniętym bootstrapem stary plik jest usuwany. Nowy token = restart procesu bez administratora.
**Granica etapu:** brak logowania cookie, sesji i zmian w autoryzacji API/SignalR (etap 3c). Hasher zarejestrowany w DI jako singleton.


## ADR-019: Logowanie Web cookie, CSRF, blokada i zamknięcie Web UI/API/SignalR (etap 3c)

**Schemat:** jedyny schemat Web to cookie `smtp4dev.auth` (`HttpOnly`, `SameSite=Strict`, `Secure` przy HTTPS, sesyjne, ważność 8 h z przesuwaniem, ścieżka = `BasePath`). Claimy: id, login, rola, `SecurityStamp`, flaga wymuszonej zmiany hasła i uprawnienia (`CanMarkMessagesRead`/`CanDeleteMessages`). Przy **każdym** żądaniu `AppCookieEvents.ValidatePrincipal` wczytuje użytkownika z bazy: konto usunięte, wyłączone, bez hasła albo z innym `SecurityStamp` = sesja odrzucona i cookie skasowane; w pozostałych przypadkach rola i uprawnienia są odświeżane z bazy (zmiana roli działa od następnego żądania). Brak logowania daje 401, brak uprawnień 403, bez przekierowań (SPA sama pokazuje stronę logowania).
**Upstream Basic Auth usunięty z potoku:** `AddBasic<UserValidationService>` (hasła plaintext z `ServerOptions.Users`) i `UserValidationService` jako `IAuthorizationHandler` (który przy `WebAuthenticationRequired=false` zatwierdzał **każde** wymaganie) nie są rejestrowane. Plik `UserValidationService.cs` zostaje bez zmian (minimalny konflikt z upstream). `WebAuthenticationRequired` jest ignorowane: logowanie jest wymagane zawsze. `ServerOptions.Users` nadal służą SMTP/IMAP/POP3 do etapów 8–9.
**Polityki:** `AuthenticatedUser` (zalogowany, bez zaległej zmiany hasła) = `DefaultPolicy` = `FallbackPolicy`; `AdminOnly` = to samo + rola Administrator; `PasswordChange` = samo zalogowanie (tylko `POST /api/account/change-password`). Anonimowo: pliki statyczne SPA (z nimi strona logowania, przeniesione przed `UseAuthentication`), `GET /api/account/me`, `POST /api/account/login|logout` i `/setup`. Swagger UI i `swagger.json` przeniesione za `UseAuthorization`, więc też wymagają logowania. Hub `/hubs/notifications` objęty `FallbackPolicy` (negocjacja i WebSocket bez cookie = 401). Test architektoniczny `WebAuthorizationTests.OnlyWhitelistedEndpoints_AllowAnonymous` pilnuje listy anonimowych akcji.
**CSRF:** antiforgery z nagłówkiem `X-XSRF-TOKEN`. Token do nagłówka SPA czyta z cookie `XSRF-TOKEN` (nie-`HttpOnly`, `SameSite=Strict`), które ustawia każda odpowiedź `/api/account/*` (axios dokłada nagłówek sam, tylko dla tego samego pochodzenia). Globalny filtr `CookieAntiforgeryFilter` wymaga tokenu dla POST/PUT/PATCH/DELETE uwierzytelnionych cookie; przyszłe schematy bez cookie (token API) nie podlegają CSRF. Logowanie też wymaga tokenu (ochrona przed login CSRF). Po zalogowaniu, wylogowaniu i zmianie hasła wydawany jest nowy token (token jest związany z tożsamością).
**Blokada:** `LoginLockoutOptions` — 5 nieudanych prób z rzędu = blokada 15 min (`AppUser.LockoutEnd`); licznik zwiększany atomowo w SQL; w czasie blokady hasło nie jest sprawdzane i blokada nie jest przedłużana; udane logowanie zeruje licznik. Błędne obecne hasło przy zmianie hasła liczy się jak nieudane logowanie. Jeden komunikat dla nieznanego loginu, złego hasła, konta wyłączonego i zablokowanego; dla nieznanego loginu weryfikowany jest hash zastępczy (zbliżony czas odpowiedzi). Log zawiera id konta i powód, nigdy hasło ani login z nieudanej próby nieznanego konta.
**Zmiana hasła:** `POST /api/account/change-password` (obecne, nowe, potwierdzenie; polityka haseł z ADR-018; nowe ≠ obecne). Udana zmiana zmienia `SecurityStamp` (inne sesje tracą ważność), czyści `MustChangePassword` i loguje bieżącą sesję ponownie. Przy `MustChangePassword=true` wszystkie inne endpointy zwracają 403, a SPA przekierowuje na `/change-password`. Kto ustawia flagę: zarządzanie użytkownikami w etapie 4.
**SPA:** trasy `#/login` i `#/change-password` (`components/login.vue`), globalny guard routera na podstawie `/api/account/me`, menu z „Change password” i „Sign out”, przy 401 w trakcie pracy przeładowanie do strony logowania. Gdy nie ma administratora, strona logowania pokazuje link do `/setup`.
**Ograniczenia (świadome):** wylogowanie kasuje cookie w przeglądarce, ale skradzione cookie jest ważne do wygaśnięcia, chyba że zmieni się `SecurityStamp`. Hub SignalR nadal rozsyła zdarzenia do wszystkich **zalogowanych** (`Clients.All`) do etapu 6. Każdy zalogowany ma dziś pełny dostęp do API, bo jedynym kontem jest administrator; `AdminOnly` na endpointach administracyjnych razem z zakładaniem zwykłych użytkowników w etapie 4. Tokeny API (`Authorization: Bearer`) odłożone, bo wymagają też endpointów wydawania/unieważniania i UI. Aplikacja Desktop (Windows, WebView) również pokaże stronę logowania.

## ADR-020: Zarządzanie użytkownikami, role i uprawnienia administracyjne (etap 4)

**API:** `api/admin/users` (`AdminUsersController`, `[Authorize(Policy = AdminOnly)]` na klasie): `GET` lista i `GET {id}`, `POST` tworzenie, `PUT {id}` zmiana (pola opcjonalne: `displayName`, `role`, `isEnabled`, `mustChangePassword`, `canMarkMessagesRead`, `canDeleteMessages`), `POST {id}/reset-password`, `POST {id}/unlock`, `DELETE {id}`. Logika w `Server/Identity/UserAdministrationService`. Odpowiedzi to `AdminUserView` bez hasha, `SecurityStamp` i licznika błędów. Zmiany wymagają nagłówka antiforgery (globalny filtr z ADR-019). Kody: 400 walidacja, 404 brak konta, 409 zajęty login albo naruszenie ochrony administratora.
**Hasła:** administrator podaje hasło tymczasowe przy tworzeniu i resecie (z potwierdzeniem, polityka z ADR-018, bez loginu w haśle). Konto po utworzeniu i po resecie ma `MustChangePassword=true`. Serwer nigdy nie zwraca hasła i nie loguje jego wartości (test przechwytuje logi). Reset czyści blokadę. Reset i wymuszenie zmiany własnego konta przez panel są odrzucane (do tego jest „Change password”).
**SecurityStamp:** zmiana roli, `IsEnabled`, `MustChangePassword`, uprawnień i hasła generuje nowy stamp, więc istniejące sesje użytkownika tracą ważność od następnego żądania (walidacja cookie z ADR-019). Zmiana samej nazwy wyświetlanej nie wylogowuje. Gdy administrator zmienia własne konto, kontroler wydaje mu nowe cookie.
**Ochrona administratora:** administrator nie może odebrać sobie roli, wyłączyć ani usunąć własnego konta. Nie można zdegradować, wyłączyć ani usunąć ostatniego aktywnego administratora (aktywny = rola Administrator, `IsEnabled`, ustawione hasło). Operacje na kontach administratorów są serializowane semaforem w procesie (test równoległej wzajemnej degradacji dwóch adminów zostawia jednego).
**Uprawnienia do wiadomości (decyzja właściciela nr 1):** nowe polityki `CanMarkMessagesRead` i `CanDeleteMessages` = zalogowany bez zaległej zmiany hasła oraz (rola Administrator albo claim uprawnienia). Domyślnie zwykły User ich nie ma. `markRead`/`markAllRead` wymagają pierwszej, `DELETE api/messages/{id}` i `DELETE api/messages/*` drugiej. SPA nie oznacza wiadomości automatycznie jako przeczytanej bez uprawnienia. **Zakres** (tylko własne wiadomości) przychodzi z ACL w etapie 5+; do tego czasu User z uprawnieniem usuwania może usuwać w każdym mailboxie, który widzi.
**AdminOnly na istniejących endpointach:** `POST api/server` (ustawienia, start/stop), cały `SessionsController` i `ServerLogController`, `PUT api/messages` (import), `POST api/messages/send`, `{id}/reply`, `{id}/relay`. Test architektoniczny `WebAuthorizationTests.AdministrativeEndpoints_RequireAdminOnly_AndMessageActionsRequirePermissions` pilnuje tej mapy.
**`GET api/server`:** dostępny dla zalogowanych, ale nigdy nie zwraca `Users[].Password` ani `RelayPassword` (także administratorowi). Zwykły User dostaje dodatkowo pustą listę kont SMTP/IMAP, puste pola relay i skryptów walidacji oraz `settingsAreEditable=false`. `POST api/server`: puste hasło konta SMTP/IMAP oznacza „bez zmian” dla istniejącego loginu (nowe konto bez hasła = 400); puste `RelayPassword` przy niepustym loginie relay oznacza „bez zmian”, a przy pustym loginie kasuje hasło. Test `SecurityGaps/ServerApiHidesSecretsTests` (dawniej `ServerApiExposesSecretsTests`) odwrócony, `Category=SecurityGapFixed`.
**SPA:** zakładka „Users” (`components/useradmin.vue`, trasa `#/users`) tylko dla administratora; dla User ukryte zakładki Sessions i Server Log, przycisk ustawień, Compose/Import/Relay/Reply; Delete/Clear i „Mark all read” wyłączone bez uprawnień. Ukrycie w UI jest wygodą, granicą jest serwer.
**SignalR:** połączenia z rolą Administrator trafiają do grupy `administrators` (`NotificationsHub.OnConnectedAsync`); `sessionschanged`, `sessionupdated` i `serverlogreceived` idą tylko do tej grupy (test `SecurityGaps/SignalRAdministrativeEventsTests`, `SecurityGapFixed`). Zmiana roli działa dla nowych połączeń; otwarte połączenie zdegradowanego administratora zostaje w grupie do rozłączenia, ale jego cookie traci ważność przez nowy `SecurityStamp`, więc po przeładowaniu nie połączy się ponownie jako admin.
**Ograniczenia (świadome):** zdarzenia mailboxów (`messageschanged`, `folderschanged`) nadal do wszystkich zalogowanych (podział per użytkownik w etapie 6). Brak audit logu w DB (ADR-013), na razie wpisy Serilog z id administratora, id konta i nazwami zmienionych pól. Tokeny API nadal odłożone.

## ADR-021: Pola wiadomości pod ACL, odbiorcy z koperty i backfill (etap 5a)

**Realizacja ADR-007.** Nowe kolumny na `Messages` (częściowa klasa `DbModel/Message.Acl.cs`; w upstreamowym `Message.cs` zmienione tylko słowo `partial`): `EnvelopeFrom`, `EnvelopeFromDomain`, `HeaderFrom`, `HeaderFromDomain`, `MessageIdHeader`, `ClientAddress` (tekst), `ClientAddressBytes` (16 B), `ClientName`, `LocalAddress`, `LocalPort`, `AuthenticatedUser`, `AclDataSource`, `AclDataGaps`. Tabela `MessageRecipients` (`MessageId` FK kaskadowo, `Kind` = `EnvelopeRcpt`, `Address` do wyświetlania, `NormalizedAddress`, `Domain`, `IsDelivered`). Konfiguracja EF w `Data/MessageAclModelConfiguration.cs` (jedna linia wpięcia w `Smtp4devDbContext`), migracja `20261204070918_AddMessageAclFields`.
**Indeksy:** `Messages`: `EnvelopeFrom`, `EnvelopeFromDomain`, `HeaderFrom`, `HeaderFromDomain`, `ClientAddressBytes`, `LocalPort`, `AclDataSource`. `MessageRecipients`: `(NormalizedAddress, MessageId)` i `(Domain, MessageId)` pod `EXISTS` w filtrze ACL, unikalny `(MessageId, Kind, NormalizedAddress)` (duplikaty RCPT zapisywane raz).
**Kopie per mailbox (ADR-008):** każdy wiersz `Message` ma własny komplet pól i własne wiersze odbiorców; `IsDelivered` odpowiada `DeliveredTo` danej kopii. IMAP COPY klonuje pola i odbiorców (`MessageAclDataBuilder.CopyTo`).
**Normalizacja (`Server/Acl/AclAddressNormalizer`):** adres bez `<>` i trasy źródłowej, domena z Punycode zdekodowanym do Unicode (`IdnMapping`), NFC, małe litery w całym adresie (świadomie także część lokalna); literały `[1.2.3.4]` bez zmian; wartości z białymi znakami, przecinkami lub dłuższe niż 998 znaków nie są adresem. IP: IPv4-mapped → IPv4, bez scope id; bajty zawsze 16 (IPv4 jako `::ffff:a.b.c.d`), więc zakres CIDR to `BETWEEN` na BLOB w SQLite (sprawdzone testem). **Etap 5c musi normalizować wartości reguł tymi samymi funkcjami.**
**`SENDER_DOMAIN` (decyzja nr 3):** dane do OR są w dwóch kolumnach z indeksami (`EnvelopeFromDomain`, `HeaderFromDomain`); samo dopasowanie w etapie 5c.
**Źródło i braki:** `AclDataSource` = `Pending` (0, wiersze sprzed migracji) | `Smtp` | `Backfilled` | `Imported` | `ImapAppend`. `AclDataGaps` (flagi) jawnie oznacza wartości, których nie ma albo które nie pochodzą z rzeczywistej transakcji SMTP: `EnvelopeSender`, `EnvelopeRecipients`, `HeaderFrom`, `ClientAddress`, `ClientName`, `LocalEndpoint`, `AuthenticatedUser`. Wartość `null` **bez** flagi to wartość znana i pusta (nadawca `<>`, brak nagłówka From, sesja bez SMTP AUTH). Import `.eml` zapisuje kopertę odtworzoną z nagłówków, ale z flagami kopertowymi; IMAP APPEND nie ma koperty ani połączenia SMTP. Etap 5c decyduje, jak reguła traktuje wiersz z flagą (rekomendacja: reguła danego typu nie dopasowuje wartości oznaczonej jako brak).
**Biblioteka SMTP (ryzyko z GAP-ANALYSIS, wiersz 22; etap 5b z mapy zrobiony razem z 5a):** `IConnectionChannel.LocalEndPoint` i `ISession.LocalEndPoint` jako domyślne składowe interfejsu (zwracają `null`, więc zewnętrzne implementacje kompilują się bez zmian), `TcpClientConnectionChannel` zapisuje `Socket.LocalEndPoint` w konstruktorze, `AbstractSession.LocalEndPoint` z setterem, `ServerOptions.OnCreateNewSession` przepisuje go z kanału. 5 plików, +30 linii, zmiana nadaje się do zgłoszenia upstream. `ClientAddress` sesji już był rzeczywistym zdalnym adresem gniazda; zmieniła się tylko normalizacja przy zapisie. Encja `Listener` i `ListenerId` dopiero w etapie 11; do tego czasu listener identyfikuje para `LocalAddress`/`LocalPort` (stąd da się później uzupełnić `ListenerId`).
**Backfill:** migracja tylko zmienia schemat i zostawia istniejące wiersze jako `Pending`; uzupełnia je `Server/Acl/MessageAclBackfillService` w `Startup` zaraz po migracjach (wzorzec upstreamowego uzupełniania `MimeMetadata`), partiami po 200, idempotentnie, przed startem serwera SMTP i przycinaniem sesji. Powód: normalizacja IDN/NFC i parsowanie nagłówka From wymagają kodu .NET, a SQL dałby inną normalizację niż przy odbiorze. Źródła: koperta z `From`/`To`/`DeliveredTo` (`To = NULL` → brak koperty; `From = NULL` przy znanym `To` → brak nadawcy), nagłówki z `Data` (MimeKit, tylko nagłówki), IP i HELO z zachowanej `Session`. `LocalEndpoint` i `AuthenticatedUser` nigdy nie były zapisywane, więc w backfillu zawsze są oznaczone jako brak. Wyjątek przy jednej wiadomości nie przerywa startu (wiersz dostaje `Backfilled` z pełnym zestawem flag braków). Po backfillu IP zostaje na wiadomości także po przycięciu sesji. **Znane ograniczenie:** upstreamowy `PunyCodeReplacer` (wzorzec `xn--[a-z0-9]+` bez `-`) zapisuje w `From`/`To`/`DeliveredTo` zepsute domeny IDN z myślnikiem w etykiecie ACE (np. `xn--bcher-kva` → `≆≎≈-kva`); backfill nie odtworzy oryginału, więc takie stare adresy zostają zniekształcone. Nowe wiadomości liczą pola ACL z surowych danych SMTP i tego błędu nie mają. Poprawka samego `PunyCodeReplacer` (zmienia upstreamowe kolumny wyświetlane) to osobne zadanie.
**Granica etapu:** brak reguł i egzekwowania ACL oraz zmian w API/UI. `ApiModel.Message` nie eksponuje nowych pól.

## ADR-022: Reguły ACL i centralny `MessageAccessService` (etap 5c)

**Realizacja ADR-005 i ADR-006.** Encje w `DbModel/AccessRule.cs`: `AccessRuleGroup` (Id, UserId → `AppUsers` kaskadowo, `Operator` = `Or`|`And`, `ParentGroupId` → grupa nadrzędna kaskadowo, `IsEnabled`, `CreatedAt`) i `AccessRule` (Id, GroupId kaskadowo, `Type` zapisany jako tekst, np. `RECIPIENT_EMAIL`, `Value` znormalizowana, `IsEnabled`, `CreatedAt`). Konfiguracja w `Data/AccessRuleModelConfiguration.cs` (jedna linia wpięcia), migracja `20261204073046_AddAccessRules` (tylko nowe tabele). Usunięcie użytkownika usuwa jego grupy i reguły.
**Wartości reguł (`Server/Acl/AccessRuleValueNormalizer`):** te same funkcje `AclAddressNormalizer` co przy odbiorze (ADR-021). Adres musi mieć domenę; `SENDER_DOMAIN` przyjmuje też `@domena`; `SOURCE_IP` bez prefiksu; `SOURCE_IP_SUBNET` w postaci kanonicznej, adres z bitami hosta jest odrzucany z podpowiedzią (`192.168.1.77/24` → „podsieć to 192.168.1.0/24”); `SMTP_LISTENER` = `port` (dowolny adres) albo `adres:port` / `[IPv6]:port`. Bez wildcardów i regexów (ADR-006): `*` jest zwykłym znakiem adresu. Wartość jest normalizowana ponownie przy budowie filtra, więc ręcznie wpisana do bazy niepoprawna wartość nie dopasowuje niczego (log ostrzeżenia), a pozostałe reguły działają.
**Semantyka dopasowania:**
- `RECIPIENT_EMAIL`: `EXISTS` w `MessageRecipients` z `IsDelivered = 1`, czyli tylko kopia wiadomości dostarczona do tego adresu (ADR-008). Użytkownik nie widzi tej samej wiadomości kilka razy, gdy kopie trafiły do różnych mailboxów; reguły nadawcy, IP i listenera widzą każdą kopię.
- `ENVELOPE_SENDER` = `EnvelopeFrom`; `HEADER_FROM` = `HeaderFrom`; `SENDER_DOMAIN` = `EnvelopeFromDomain` **lub** `HeaderFromDomain` (decyzja nr 3), bez subdomen. Pusty nadawca `<>` nie pasuje do niczego.
- `SOURCE_IP` = równość 16 bajtów `ClientAddressBytes` (IPv4 i IPv4-mapped są tym samym adresem); `SOURCE_IP_SUBNET` = zakres `ClientAddressBytes >= start AND <= end` na BLOB przez funkcję `Data/AclDbFunctions.BytesBetween` (EF nie tłumaczy porównań `byte[]`). Podsieć IPv6 obejmująca `::ffff:0:0/96` obejmuje też adresy IPv4 (spójne z zapisem).
- `SMTP_LISTENER` = `LocalPort` (+ `LocalAddress`) do czasu encji `Listener` w etapie 11.
**Braki danych:** reguła nie dopasowuje wartości oznaczonej flagą w `AclDataGaps`, nawet jeśli kolumna ma wartość (np. import `.eml`: koperta odtworzona z nagłówków nie pasuje do `RECIPIENT_EMAIL`/`ENVELOPE_SENDER`, ale `HEADER_FROM` i domena z nagłówka pasują). `SENDER_DOMAIN` sprawdza flagę osobno dla koperty i dla nagłówka. Wiersze `Pending` (przed backfillem) są dla User niewidoczne.
**Zakres (`Server/Acl/MessageAccessService`, `IMessageAccessService`, zarejestrowany w DI jako scoped):** `GetPrincipalAsync(userId)` ładuje użytkownika i włączone reguły do niezmiennej migawki `AccessPrincipal` (Administrator; User z drzewem grup; `None` dla nieznanego, wyłączonego albo z nieznaną rolą). `GetScopePredicate` składa predykat LinqKit `PredicateBuilder` bez `Invoke`, więc EF tłumaczy go w całości na SQL (sprawdzone `ToQueryString` i zapytaniami z `Count`/`Skip`/`Take`). Administrator = `true`; User bez reguł = `false`; grupy główne łączone OR; w grupie OR albo AND; pusta grupa, AND z niepoprawną regułą i wyłączona grupa (z całym poddrzewem) nie dopasowują niczego. W v1 UI pokaże jedną grupę OR (ADR-006). `ApplyScope(query, principal)` = `query.Where(predicate)`, do użycia jako pierwszy krok (ADR-005). `GetAuthorizedMessageAsync` z ADR-005 dojdzie razem z pierwszym użyciem (etap 6), żeby nie zgadywać kontraktu 404.
**Granica etapu:** brak podpięcia pod kontrolery, SignalR, IMAP i POP3 (etapy 6–9) oraz API/UI do zarządzania regułami. Migawka principala nie jest cache'owana; odświeżanie po zmianie reguł rozstrzygnie etap, który ją podepnie.
