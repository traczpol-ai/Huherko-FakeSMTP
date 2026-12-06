# Raport bezpieczeństwa (etap 15)

Data: 2026-12-04. Gałąź `feature/multi-user-access-control`, baza upstream `efbf4b29`. Zakres: zmiany forka
z etapów 0–14 (etap 13 pominięty decyzją właściciela). Raport opiera się na kodzie, testach automatycznych
i ADR-001…035; nie był to zewnętrzny test penetracyjny.

## Model zagrożeń

| Aktor | Cel ataku | Główne zabezpieczenia |
|---|---|---|
| Anonim w sieci | panel, API, SignalR, IMAP/POP3 | logowanie zawsze wymagane, panel na 127.0.0.1, zapora `LocalSubnet`, anonimowy IMAP/POP3 wyłączony |
| User | cudze wiadomości (IDOR, wyszukiwanie, liczniki, IMAP/POP3, SignalR) | `MessageAccessService` jako pierwszy filtr SQL w każdym kanale; 404 jak dla nieistniejącej |
| User | eskalacja (ustawienia, relay, użytkownicy, reguły, sesje, log) | polityka `AdminOnly`, test architektoniczny mapy endpointów |
| Nadawca poczty | XSS / śledzenie przez HTML wiadomości | sanitizacja na serwerze, `iframe sandbox` bez skryptów, CSP, `nosniff`, załączniki jako `attachment` |
| Nadawca / skrypt | użycie Huherko FakeSMTP jako przekaźnika | relay OFF domyślnie, trzy warstwy blokady; przy włączonym relay wychodzi tylko to, co pasuje do reguł administratora, bez reguł domyślnych (ADR-048); warunki z nagłówków (`From`, `Received`, EHLO) można podrobić, zaufany jest tylko `SOURCE_IP` |
| Strona w przeglądarce administratora | CSRF, DNS rebinding na `/setup` | antiforgery, `SameSite=Strict`, kontrola `Host` i nagłówków proxy |
| Lokalny użytkownik Windows | podmiana programu, odczyt bazy, token bootstrapu | ACL katalogu programu i danych, konto wirtualne usługi, token z ACL |

## Luki upstream i ich stan

| # | Luka upstream (GAP-ANALYSIS / etap 2) | Stan | Gdzie / test |
|---|---|---|---|
| 1 | Web UI i API bez logowania | ✅ naprawione (etap 3c) | ADR-019, `WebAuthorizationTests` |
| 2 | `GET /api/server` zwraca hasła użytkowników i relay | ✅ naprawione (etap 4) | `SecurityGaps/ServerApiHidesSecretsTests` |
| 3 | Brak ACL wiadomości w Web/API | ✅ naprawione (etap 6) | `MessageAccessControllerTests`, `CrossChannelAclMatrixTests` |
| 4 | SignalR do `Clients.All`, hub z metodami wysyłającymi | ✅ naprawione (etap 6) | `SignalRPerUserMessageEventsTests`, `SignalRAdministrativeEventsTests` |
| 5 | IMAP `FETCH` po ID bez sprawdzenia mailboxa | ✅ naprawione (etap 8) | `ImapFetchIgnoresMailboxTests` |
| 6 | POP3 `PASS` przyjmuje dowolne hasło | ✅ naprawione (etap 9) | `Pop3PassAcceptsAnyPasswordTests` |
| 7 | Każdy może zmieniać ustawienia, relay, skrypty | ✅ naprawione (etap 4, 10b) | `WebAuthorizationTests`, `ExternalRelayTests` |
| 8 | Relay działa po samym wpisaniu serwera | ✅ naprawione (etap 10b) | ADR-028, `Relay/*` |
| 9 | `iframe` HTML bez `sandbox`, zdalne zasoby przez CSS | ✅ naprawione (etap 10c) | `HtmlIframeWithoutSandboxTests`, `MessageHtmlSanitizerTests`, `MessageHtmlSecurityTests` |
| 10 | `sortColumn` bez kontroli do Dynamic LINQ | ✅ naprawione (etap 7) | ADR-024, `MessageSearchAclTests` |
| 11 | `NumberOfMessagesToKeep=100` cicho kasuje | ✅ naprawione (etap 14) | ADR-034, `RetentionAndDiagnosticsTests` |
| 12 | `--nousersettings`/`--baseappdatapath` ignorowane | ✅ naprawione (etap 10b) | `HostingEnvironmentHelperTests` |
| 13 | Brak audytu | ✅ dodany (etap 14) | ADR-033, `AuditLogTests` |
| 14 | Hasła IMAP/POP3 otwartym tekstem | ⚠️ częściowo: TLS na dodatkowych listenerach (etap 11b), domyślne bez TLS; od O5 ostrzeżenie w logu i diagnostyce | ADR-031, ADR-041, `PlaintextMailListenerCheckTests` |
| 15 | Odbiorcy z koperty (BCC) widoczni w liście i widoku | ✅ naprawione (O1) | ADR-037, `RecipientVisibilityTests`, `EnvelopeRecipientsVisibleToUserTests` |

## Kontrole, które warto znać

- **Hasła:** PBKDF2-HMAC-SHA512 (Identity v3), polityka 12+ znaków, blokada 5 prób / 15 min wspólna dla Web, IMAP,
  POP3; jeden komunikat dla każdego powodu odmowy; hash zastępczy dla nieznanego loginu (zbliżony czas).
- **Sesje:** cookie HttpOnly, SameSite=Strict, walidowane z bazą przy każdym żądaniu (`SecurityStamp` i sesja
  serwera `WebSessions`; wylogowanie unieważnia sesję, 8 h bezczynności ją kończy).
- **Bootstrap:** jednorazowy, CLI ze stdin albo `/setup` lokalnie/z tokenem; zamyka się na stałe.
- **ACL:** jeden filtr SQL dla Web, IMAP, POP3, SignalR, wyszukiwania, liczników i podglądu reguł; reguła nie
  dopasowuje wartości oznaczonej jako brak danych; konto wyłączone/bez reguł nie widzi niczego.
- **Test architektoniczny** zabrania kontrolerom metod repozytorium bez principala i bezpośredniego `DbContext.Messages`.
- **Odpowiedzi:** `nosniff` globalnie, CSP na treści HTML, `private` cache dla treści, `no-store` dla API reguł.
- **Audyt:** bez sekretów (wymuszone w kodzie), append-only triggerami.
- **Certyfikat TLS z panelu (ADR-047):** tylko Administrator, hasło PFX nie jest zapisywane ani logowane, plik bez
  hasła w katalogu danych chronionym ACL (Linux `0600`), limit 256 KB, walidacja klucza, dat i przeznaczenia,
  zmiana i odrzucona próba w audycie.
- **Funkcje z upstream (ADR-049):** hurtowe usuwanie z tym samym uprawnieniem i zakresem ACL co pojedyncze (limit
  500), hurtowy relay i surowy EML tylko dla Administratora i przez reguły relay; przy surowym EML każdy nadawca
  (koperta, From, Sender) musi przejść reguły, a `Received` z pliku nie otwiera reguł serwera pośredniego; własne
  nagłówki bez nagłówków nadawcy, adresatów, MIME i śladu transportu, bez CR/LF (wstrzykiwanie nagłówków).
  Ryzyko: token API Administratora pozwala wysłać dowolnie zbudowaną wiadomość tam, gdzie dopuszczają ją reguły.
- **Windows:** konto wirtualne usługi, LocalSystem odrzucane, ACL bez dziedziczenia, zapora bez Any, hasło
  administratora tylko przez stdin.

## Wyniki testów (etap 15)

Środowisko: kontener Ubuntu 24.04, .NET SDK 10.0.115, Node 22, pwsh 7.7.0, Pester 5.9.1, PSScriptAnalyzer 1.24.0,
Chromium podpięte pod Playwright 1.57, bez IPv6 (`FAKESMTP_E2E_ARGS=--disableipv6`). Konfiguracja Release.

| Suita | Baseline upstream (etap 1) | Po etapie 14 | Etap 15 |
|---|---|---|---|
| `Rnwood.SmtpServer.Tests` | 231 / 6 / 1 | 235 / 6 / 1 (etap 5a) | **235 / 6 / 1** (6 = IPv6/drugi interfejs, środowiskowe) |
| `Huherko.FakeSmtp.Tests` bez E2E | 174 / 1 / 1 | 919 / 0 / 1 | **941 / 0 / 1** (+22 nowe) |
| `Huherko.FakeSmtp.Tests` E2E (Playwright, procesy) | 53 / 0 / 1 | 75 / 0 / 0 | **75 / 0 / 0** |
| Pester (`deploy/windows/tests`) | — | 85 / 0 | **85 / 0** |
| PSScriptAnalyzer | — | 0 uwag | **0 uwag** |
| `npm run lint` | 3 błędy / 34 ostrzeżenia | 3 / 34 | **3 / 34** (błędy w plikach konfiguracyjnych upstream) |
| Build | 0 błędów | 0 błędów | **0 błędów** (ostrzeżenia NU1902/NU1903, patrz O4) |

Format: passed / failed / skipped. Nowe testy etapu 15: `Acl/CrossChannelAclMatrixTests` (21: każdy typ reguły,
reguły OR, konto bez reguł, wyłączone i administrator przez Web/IMAP/POP3/SignalR; IDOR na 8 endpointach dla każdej
pary użytkownik–cudza wiadomość; IMAP `UID FETCH` i POP3 `RETR`/`TOP` poza widokiem) i
`SecurityGaps/EnvelopeRecipientsVisibleToUserTests` (1, opisuje otwartą lukę O1). Kontrola: celowe zepsucie
dopasowania `SENDER_DOMAIN` po nagłówku daje 2 czerwone testy macierzy.

## Otwarte sprawy

Propozycje do decyzji właściciela; nic z tego nie zostało zaimplementowane w etapie 15.

| # | Sprawa | Ryzyko | Propozycja |
|---|---|---|---|
| O1 | Odbiorcy z koperty (To/BCC) widoczni dla User | ✅ **naprawione** (ADR-037) | User widzi z koperty tylko adresy z nagłówków To/Cc i własne; uprawnienie `CanViewAllRecipients` nadaje administrator (domyślnie wyłączone, audytowane); wyszukiwanie i sortowanie nie zdradzają ukrytych adresów |
| O2 | Tokeny API dla automatyzacji (decyzja nr 4) | ✅ **zrobione** (ADR-042) | jak w propozycji, plus: konta, reguły ACL, tokeny i hasło tylko z sesji przeglądarki; ważność 1–365 dni (domyślnie 90), najwyżej 20 aktywnych; audyt odmowy tylko dla znanego tokenu i najwyżej raz na godzinę (bez zalewania dziennika). Propozycja była: schemat `Authorization: Bearer fakesmtp_<prefiks>_<sekret>`, token pokazany raz, w bazie SHA-256, w imieniu użytkownika z jego rolą i ACL, ważność i unieważnienie, `LastUsedAt`, audyt wydania/unieważnienia/użycia odmówionego, UI „API tokens” w profilu i u administratora, bez CSRF (brak cookie). Model danych już istnieje (etap 3a) |
| O3 | SMTP AUTH z `ServerOptions.Users` (hasła jawnym tekstem w pliku) | ✅ **naprawione** (ADR-040) | SMTP AUTH kontami z bazy (PLAIN/LOGIN, wspólna blokada); `Users` przestarzałe, tylko dla loginów spoza bazy, ostrzeżenie w diagnostyce; naprawione podwójne wywołanie walidacji w bibliotece SMTP |
| O4 | Podatne zależności (AngleSharp 1.4.0, MailKit 4.15.1, System.Security.Cryptography.Pkcs 10.0.0) | ✅ **naprawione** (ADR-037) | MailKit/MimeKit 4.18.2 (Pkcs 10.0.13 przechodnio), AngleSharp 1.11.0 przypięty bezpośrednio; `dotnet list package --vulnerable` = brak |
| O5 | Domyślny IMAP/POP3 bez TLS | ⚠️ **ograniczone** (ADR-041): ryzyko zostaje w sieci niezaufanej, ale jest widoczne | ostrzeżenie w logu startu i w diagnostyce dla każdego listenera IMAP/POP3 poza loopback bez wymuszonego TLS; domyślne ustawienia bez zmian (zgodność); instrukcja w `listenery.md`. Do decyzji właściciela: wyłączenie IMAP/POP3 domyślnie w instalatorze Windows |
| O6 | Weryfikacja na prawdziwym Windows | ⚠️ **otwarte, udokumentowane** (ADR-043): pierwszy przebieg `smoke` na GitHubie (run 47401590902) znalazł błąd konta usługi, poprawka w etapie 12b czeka na scalenie | lista testu ręcznego [`windows-test-reczny.md`](windows-test-reczny.md) (paczka, instalacja, ACL, zapora, verify, funkcje fork, odzyskanie dostępu, aktualizacja, deinstalacja); zamknąć po scaleniu 12b i zielonym `smoke` albo po ręcznym przejściu listy |
| O7 | Odzyskanie dostępu po utracie wszystkich administratorów | ✅ **naprawione** (ADR-039) | `--reset-admin-password --admin-user <login>`: tylko CLI na serwerze, hasło ze stdin, odblokowanie i rola Administrator, unieważnienie sesji, audyt `user.admin_recovered` |
| O8 | Unieważnianie sesji przy wylogowaniu | ✅ **naprawione** (ADR-038) | tabela `WebSessions`, identyfikator sesji w cookie, „Sign out” unieważnia tylko bieżącą sesję (inne urządzenia zostają), kopia cookie po wylogowaniu = 401 |

## Ryzyka rezydualne (akceptowane)

- Huherko FakeSMTP przyjmuje pocztę SMTP od każdego, kto dosięgnie portu (to jego funkcja); ochrona = zapora.
- Ktoś z dostępem do pliku bazy może czytać wiadomości i zmienić audyt.
- Ktoś z dostępem do katalogu danych (konto usługi, Administratorzy, kopie zapasowe) ma klucz prywatny certyfikatu
  wgranego w panelu; administrator (także token API administratora) może podmienić certyfikat TLS serwera.
- Brak MFA/SSO; panel powinien być dostępny tylko lokalnie albo przez reverse proxy z TLS.
