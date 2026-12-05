# GAP-ANALYSIS — smtp4dev → kontrolowany, wieloużytkownikowy mail sink

Stan bazowy: upstream `rnwood/smtp4dev`, gałąź `master`, commit `efbf4b29` (2026-11-21), `git describe`: `3.17.0-ci20261121105-1-gefbf4b29`, ostatnie stabilne wydanie `3.16.1`. Stack: .NET 10, ASP.NET Core, EF Core + SQLite, Vue 3 + Element Plus + Vite, MailKit/MimeKit, własna biblioteka SMTP (`smtpserver/Rnwood.SmtpServer`), IMAP na forku LumiSoft (`imapserver/New.LumiSoft.Net`), własny serwer POP3 (`Huherko.FakeSmtp/Server/Pop3`).

Analiza wykonana przez odczyt kodu. Build i testy NIE były uruchamiane w etapie 0 (brak .NET SDK w środowisku analizy) — baseline testów jest celem etapu 1.

## Legenda kategorii decyzji

| Kod | Znaczenie |
|---|---|
| **K** | Istnieje i wystarczy skonfigurować |
| **R** | Istnieje, ale wymaga rozszerzenia |
| **N** | Nie istnieje i trzeba dodać |
| **W** | Istnieje, lecz ma być domyślnie wyłączone lub ograniczone |

## Najważniejsze ustalenia (skrót)

1. **Autoryzacja Web/API jest binarna.** `UserValidationService` + `AspNetCore.Authentication.Basic`; jedna `FallbackPolicy` „zalogowany albo `WebAuthenticationRequired=false`”. Brak ról, brak per-message ACL. Domyślnie `WebAuthenticationRequired=false` → całe UI i API są publiczne.
2. **Użytkownicy żyją w konfiguracji (`ServerOptions.Users`) z hasłami w plaintext** i są porównywane `==`. `GET /api/server` zwraca listę `Users` wraz z hasłami oraz `RelayPassword` każdemu zalogowanemu.
3. **POP3 `PASS` akceptuje dowolne hasło** (`Server/Pop3/CommandHandlers/PassCommand.cs`) — wystarczy podać niepusty login. Mailbox wybierany z `Users[].DefaultMailbox` tylko gdy `AuthenticationRequired=true`.
4. **IMAP `FETCH` szuka wiadomości po ID w `GetAllMessages()`** bez sprawdzenia mailboxa sesji (`SessionHandler.Session_Fetch`). IMAP LOGIN porównuje plaintext, a przy `AuthenticationRequired=false` wpuszcza każdego.
5. **Izolacja istnieje tylko na poziomie „Mailbox”** (routing rules w `MailboxRouter` po RCPT, nagłówkach, źródle, użytkowniku SMTP AUTH). Wiadomość pasująca do kilku mailboxów jest **kopiowana** (osobny wiersz `Message` per mailbox). Web UI pozwala wybrać dowolny mailbox parametrem `mailboxName`.
6. **Dane potrzebne do reguł ACL są częściowo ulotne:** `Message.From` = envelope MAIL FROM, `Message.To` = wszystkie RCPT (string łączony przecinkiem), `DeliveredTo` = RCPT dopasowane do mailboxa. Adres IP klienta jest tylko w `Session.ClientAddress`, a relacja `Message → Session` ma `OnDelete(SetNull)`, a sesje są przycinane (`NumberOfSessionsToKeep=100`). **Brak informacji o listenerze** (port lokalny) — biblioteka SMTP nie eksponuje `LocalEndPoint` w `ISession`.
7. **Jeden port na protokół.** `ServerOptions.Port/ImapPort/Pop3Port` + wspólny `BindAddress`/`AllowRemoteConnections`. Zmiana ustawień = `Stop()` → `TryStart()` bez rollbacku.
8. **Relay/compose/reply istnieją** (`RelayOptions`, `/api/messages/{id}/relay`, `/send`, `/{id}/reply`, `AutomaticEmails`, `AutomaticRelayExpression`). Domyślnie `RelayOptions.SmtpServer=""` → relay nieaktywny, ale każdy zalogowany może go skonfigurować przez `POST /api/server`.
9. **HTML:** sanitizacja `sanitize-html` po stronie klienta (img tylko `cid:`/`data:`), ale `iframe` bez atrybutu `sandbox`, dozwolony atrybut `style` i tag `<style>` (CSS `url()` może ładować zdalne zasoby), przycisk „Disable (DANGER!)” dostępny dla każdego, serwer zwraca surowy HTML.
10. **SignalR `NotificationsHub` rozsyła do `Clients.All`** nazwy mailboxów, zdarzenia sesji i logi serwera — wyciek metadanych.
11. **Windows Service istnieje** (`--install-service`/`--uninstall-service`, `WindowsServiceManager` przez P/Invoke `CreateService`, `UseWindowsService`). Brak skryptów PS, firewall, konta usługi, bootstrapu admina.
12. **TLS z Windows Certificate Store istnieje** (`TlsCertificateStoreThumbprint`, `CertificateHelper.LoadCertificateWithThumbprint`, kontrola `HasPrivateKey`). Brak UI wyboru certyfikatu.

## Tabela wymagań

| # | Requirement | Existing smtp4dev capability | Relevant files | Decision | Required change | Risk | Tests |
|---|---|---|---|---|---|---|---|
| **Tryb działania** |||||||
| 1 | SMTP na konfigurowalnych portach (wiele listenerów: 25, 1025, 2525) | Jeden listener SMTP (`ServerOptions.Port`, `BindAddress`), IPv4/IPv6 dual-mode | `Server/FakeSmtpServer.cs` (`TryStart`, `CreateServerOptions`), `smtpserver/Rnwood.SmtpServer/SmtpServer.cs`, `ServerOptionsBuilder.cs` | R | Lista listenerów (encja/konfiguracja), wiele instancji `SmtpServer`, identyfikator listenera przekazany do sesji | Średnie — FakeSmtpServer zakłada jedną instancję (`smtpServer`, `ListeningEndpoints`) | Unit: start 2 listenerów; E2E: wysyłka na 2 porty |
| 2 | Brak automatycznego relay/dostarczania do Internetu | Relay aktywny tylko gdy `RelayOptions.SmtpServer` niepusty; `AutomaticEmails`/`AutomaticRelayExpression` | `Server/Settings/RelayOptions.cs`, `FakeSmtpServer.TryRelayMessage`, `ProcessMessage`, `appsettings.json` | W | Flaga `ExternalRelayEnabled=false` (twarda blokada w `TryRelayMessage` i fabryce `SmtpClient`), konfiguracja tylko dla Administratora | Niskie | Unit: relay zablokowany mimo ustawionego SmtpServer |
| 3 | Relay/compose/forward domyślnie wyłączone i niedostępne dla User | `/relay`, `/send`, `/{id}/reply`, UI `messagecompose.vue`, przyciski w `messageview.vue` (`isRelayAvailable`) | `Controllers/MessagesController.cs`, `ClientApp/src/components/messageview.vue`, `messagecompose.vue` | W | Polityka `[Authorize(Policy="Admin")]` + feature flag; ukrycie w UI | Niskie | API: User → 403; Admin z flagą OFF → 403/409 |
| 4 | Zachowanie RAW MIME/EML | `Message.Data` (bajty RAW), `/raw`, `/download` | `DbModel/Message.cs`, `Server/MessageConverter.cs`, `MessagesController` | K | — (tylko ACL) | Niskie | Istniejące testy + test ACL |
| 5 | Envelope MAIL FROM i wszystkie RCPT TO | `Message.From` = MAIL FROM, `Message.To` = wszystkie RCPT (string), `DeliveredTo` = RCPT dla mailboxa | `MessageConverter.ConvertAsync`, `FakeSmtpServer.ProcessMessage` | R | Ustrukturyzowane pola: `EnvelopeFrom`, tabela `MessageRecipient` (adres, znormalizowany, delivered flag) — potrzebne do indeksowanego ACL | Średnie — migracja + backfill z istniejących stringów; Punycode decoding | Unit konwertera; test migracji (`DBMigrations`) |
| 6 | Dane sesji SMTP | `Session` (Log, ClientAddress, ClientName, daty, błędy) | `DbModel/Session.cs`, `FakeSmtpServer.OnSessionStarted/Completed`, `SessionsController` | R | Denormalizacja `ClientAddress`, `ClientName`, `ListenerId`, `LocalEndpoint`, `AuthenticatedUser` na `Message` (sesja może być przycięta → `SetNull`) | Średnie | Unit: ACL SOURCE_IP działa po usunięciu sesji |
| **Panel administratora / tożsamość** |||||||
| 7 | Panel WWW wymaga logowania | `WebAuthenticationRequired` (domyślnie false), Basic Auth (popup przeglądarki) | `Startup.cs` (`AddAuthentication`, `FallbackPolicy`), `UserValidationService.cs` | R | Cookie auth + strona logowania; `RequireAuthenticatedUser` zawsze (bez flagi); Basic tylko opcjonalnie dla API | Wysokie — E2E i klient Vue zakładają brak/Basic auth; SignalR | E2E: niezalogowany → 401/redirect dla UI, API, hub, swagger |
| 8 | Pierwszy admin przy instalacji/pierwszym starcie, bez domyślnego hasła | Brak | — | N | `BootstrapService`: CLI `--bootstrap-admin` (hasło z stdin/SecureString), web `/setup` tylko z loopback lub z jednorazowym tokenem; trwałe zamknięcie (flaga w DB) | Wysokie (bezpieczeństwo) | Unit: setup zamknięty po 1. adminie; z adresu zdalnego bez tokenu → 403 |
| 9 | Hasła hashowane, nie w plaintext/logach/historii | Hasła plaintext w `ServerOptions.Users`, porównanie `==`, ujawniane przez `GET /api/server` | `Server/Settings/UserOptions.cs`, `UserValidationService.cs`, `Controllers/ServerController.cs` (l. 68, 98, 115), `Imap/SessionHandler.Session_Login`, `Pop3/PassCommand.cs` | R+W | Użytkownicy w DB z `PasswordHasher<T>` (ASP.NET Core Identity, PBKDF2); usunięcie haseł z API; `Users` w konfiguracji → tryb legacy/import, domyślnie wyłączony | Wysokie | Unit hashowania; test że `/api/server` nie zwraca haseł |
| 10 | Admin widzi wszystkie wiadomości | Każdy widzi wszystko (w obrębie wybranego mailboxa) | `MessagesController`, `MessagesRepository` | R | Rola Administrator = scope „all” w `MessageAccessService` | Niskie | Unit |
| 11 | Admin: users/roles/reguły/listenery/TLS/retencja/logi/ustawienia | Częściowo: `settingsdialog.vue` + `POST /api/server` (porty, TLS, users, mailboxy, retencja liczbowa) — dostępne dla każdego zalogowanego | `Controllers/ServerController.cs`, `ClientApp/src/components/settingsdialog.vue`, `ServerLogController.cs` | R | Polityka Admin na `ServerController`, `ServerLogController`, `SessionsController`; nowe kontrolery admin | Średnie | API: User → 403 na wszystkich endpointach admin |
| 12 | Admin widzi sesję SMTP i pełne nagłówki, pobiera EML/załączniki | Istnieje (zakładki, `/download`, `/part/{id}/content`) | `MessagesController`, `sessionview.vue`, `messageview*.vue` | K | — (ACL) | Niskie | — |
| **Użytkownicy i role** |||||||
| 13 | Role Administrator, User | Brak ról | — | N | Encje `AppUser`, `Role` (lub enum) w `FakeSmtpDbContext` + migracja | Średnie | Unit + migracja |
| 14 | CRUD, enable/disable, reset hasła, zmiana własnego hasła, wymuszenie zmiany | Edycja listy `Users` w ustawieniach (plaintext) | `settingsdialog.vue`, `ServerController` | N | `UsersController` (admin), `AccountController` (self), flaga `MustChangePassword`, `SecurityStamp` do unieważniania sesji | Średnie | API + E2E |
| 15 | User korzysta z Web UI, IMAP, POP3 tylko w swoim zakresie | Web: dowolny mailbox; IMAP/POP3: `DefaultMailbox` z konfiguracji | `Imap/SessionHandler.GetMailboxName`, `Pop3/*Command.cs` | R | Wspólne uwierzytelnianie (DB users) dla Web/IMAP/POP3 + `MessageAccessService` | Wysokie | E2E IMAP/POP3 dla 2 użytkowników |
| **Centralna autoryzacja** |||||||
| 16 | `MessageAccessService` używany przez Web/API/IMAP/POP3/RAW/nagłówki/załączniki/search/statystyki | Brak; `IMessagesRepository` zwraca `IQueryable<Message>` per mailbox/folder | `Data/IMessagesRepository.cs`, `Data/MessagesRepository.cs` | N | `IMessageAccessService.ApplyScope(IQueryable<Message>, principal)` → `Expression<Func<Message,bool>>` (LinqKit jest już w projekcie); repozytorium przyjmuje scope; jedna ścieżka `GetAuthorizedMessage(id)` | Wysokie — każdy punkt dostępu musi przejść przez serwis | Testy macierzowe: reguła × kanał (Web/API/IMAP/POP3) |
| 17 | Reguła RECIPIENT_EMAIL (envelope RCPT) | Routing mailboxów po `Recipients` (glob/regex) | `Server/MailboxRouter.cs`, `MailboxOptions` | R | Reguła ACL na `MessageRecipient.Address` (wymaga #5) | Średnie | Unit |
| 18 | ENVELOPE_SENDER (MAIL FROM) | `Message.From` | `DbModel/Message.cs` | R | Kolumna znormalizowana + indeks | Niskie | Unit |
| 19 | HEADER_FROM | Tylko w `Data`/`MimeMetadata` (JSON) | `MimeProcessingService`, `MimeMetadata.cs` | N | Kolumna `HeaderFrom` (+ domena) wypełniana przy odbiorze + backfill | Średnie | Unit |
| 20 | SENDER_DOMAIN | Brak | — | N | Kolumna `EnvelopeFromDomain`/`HeaderFromDomain` | Niskie | Unit |
| 21 | SOURCE_IP / SOURCE_IP_SUBNET | `Session.ClientAddress` (string), filtr `SourceFilters` w routingu (wildcard/regex na IP/hostname) | `MailboxRouter`, `FakeSmtpServer` | R | `Message.ClientAddress` (znormalizowany, IPv4-mapped IPv6 → IPv4); dopasowanie CIDR — w SQLite trudne w SQL → przechowywać także postać numeryczną/bajty lub filtrować dwuetapowo | Wysokie — dopasowanie CIDR „blisko zapytania” w SQLite | Unit CIDR IPv4/IPv6 |
| 22 | SMTP_LISTENER | Brak (biblioteka nie przekazuje portu lokalnego) | `smtpserver/.../ISession.cs`, `AbstractSession.cs`, `SmtpServer.cs` | N | Dodać `LocalEndPoint` do sesji w bibliotece (zmiana upstreamowalna) + `Message.ListenerId` | Średnie — zmiana w bibliotece współdzielonej | Unit biblioteki + integracyjny |
| 23 | Reguły OR, model gotowy na AND/OR | — | — | N | Encje `AccessRule` (Type, Value, UserId, GroupId?) + `AccessRuleGroup` (operator) — w v1 jedna grupa OR | Niskie | Unit kompozycji wyrażeń |
| 24 | Egzekwowanie po stronie serwera, blisko zapytania DB; brak IDOR | Pobranie po `Guid` bez kontroli (`TryGetMessageById`); IMAP FETCH po ID z `GetAllMessages()` | `MessagesController.GetDbMessage`, `Imap/SessionHandler.Session_Fetch`, `Pop3/*` | N | Wszystkie odczyty po ID przez `scope.Where(m => m.Id == id)`; brak dostępu = 404 (nie 403) | Wysokie | Testy IDOR dla każdego endpointu `{id}` |
| **Wyszukiwanie** |||||||
| 25 | Kolejność scope → search → sort → paging | `GetSummaries`: mailbox/folder → `OrderBy` → `Where(search)` → `GetPaged` | `MessagesController.GetSummaries`, `ApiModel/IQueryableExtensions.cs` | R | Wstawić scope na początku; wynik `PagedResult.RowCount` liczony po scope | Niskie | Unit: liczniki nie ujawniają obcych wiadomości |
| 26 | Basic Search From/To/Subject/Message-ID | Jedno pole `searchTerms` (Subject, From, To, MimeMetadata, BodyText — `ToLower().Contains`) | `MessagesController.GetSummaries`, `messagelist.vue` | R | Ustrukturyzowane parametry + kolumna `MessageIdHeader` | Niskie | Unit |
| 27 | Advanced Search (daty, Cc, Source IP, Listener, Has Attachments, MAIL FROM, RCPT TO) | `ReceivedDate`, `AttachmentCount` istnieją; reszta nie | j.w. | N | Nowy obiekt zapytania `MessageSearchQuery`, UI zaawansowane | Średnie | Unit + E2E |
| 28 | Brak ujawniania liczby/podpowiedzi/statystyk spoza ACL | `GET /api/mailboxes` zwraca wszystkie mailboxy; SignalR `Clients.All` wysyła nazwy mailboxów; `/api/messages/new` | `MailboxesController`, `Hubs/NotificationsHub.cs` | R | Mailboxy filtrowane; SignalR: grupy per user/rola, payload bez szczegółów | Średnie | Test hub: user B nie dostaje zdarzeń mailboxa A |
| **Panel wiadomości** |||||||
| 29 | Zakładki MESSAGE/TEXT/HTML/HEADERS/RAW/ATTACHMENTS/SMTP SESSION | Wszystkie istnieją (`messageview*.vue`, `headers.vue`, `messagesource.vue`, `sessionview.vue`) | `ClientApp/src/components/` | K/R | Zakładka SMTP SESSION w widoku wiadomości (dziś sesje to osobny widok) — z danych denormalizowanych | Niskie | E2E |
| 30 | HTML niezaufany: bez JS, bez iframe, bez remote content | `sanitize-html` po stronie klienta, img tylko cid/data; `iframe` bez `sandbox`; `style` dozwolony; przycisk wyłączenia sanitizacji dla każdego; `DisableMessageSanitisation` | `messageviewhtml.vue`, `MessagesController.GetMessageHtml`, `ServerOptions.DisableMessageSanitisation` | R+W | `sandbox=""` (bez allow-scripts/allow-same-origin), CSP dla odpowiedzi `/html` (`default-src 'none'; img-src data: 'self'; style-src 'unsafe-inline'`), sanitizacja CSS `url()`, przycisk tylko dla Admin | Średnie | Test CSP/sandbox; E2E z HTML zawierającym `<script>`, `<iframe>`, `url(http://...)` |
| 31 | Załączniki/RAW/EML pod tym samym ACL | Endpointy `part/{partid}/*`, `/raw`, `/source`, `/download` — wszystkie przez `GetMessage(id)` | `MessagesController` | R | Wspólne `GetAuthorizedMessage` | Niskie (jeden punkt) | Testy IDOR |
| **Listenery** |||||||
| 32 | Zarządzanie listenerami SMTP/IMAP/POP3 (Name, Protocol, IP, Port, Enabled, TLS, Status) | Pojedyncze porty w `ServerOptions`, status `IsRunning`/`Exception` w `ApiModel.Server` | `FakeSmtpServer`, `ImapServer`, `Pop3/Pop3Server`, `ServerController` | N | Encja `Listener` w DB, `ListenerManager` zarządzający instancjami; ustawienia z `ServerOptions` jako domyślne/seed | Wysokie — trzy różne implementacje serwerów | Integracyjne per protokół |
| 33 | Walidacja IP lokalne/wildcard, port 1–65535, konflikt, bind() | `IPAddress.TryParse(BindAddress)`; błąd startu logowany | j.w. | N | `ListenerValidator` (NetworkInterface.GetAllNetworkInterfaces, test `Socket.Bind`) | Średnie | Unit |
| 34 | Transakcyjnie validate → start nowego → stop starego → persist, rollback | `OnServerOptionsChanged`: Stop → TryStart, bez rollback | `FakeSmtpServer.OnServerOptionsChanged`, `ImapServer`, `Pop3Server` | N | Nowy przepływ w `ListenerManager`; uwaga na zmianę tylko IP przy tym samym porcie (konflikt bind) — wymaga ścieżki stop→start→rollback | Wysokie | Unit z zajętym portem |
| **Windows / instalacja** |||||||
| 35 | Windows Service | `--install-service`, `--uninstall-service`, `--service`, `UseWindowsService`, EventLog sink | `Program.cs`, `WindowsServiceManager.cs` | K/R | Wykorzystać istniejące; dodać parametry (konto usługi, katalog danych) | Niskie | Ręczne/CI Windows |
| 36 | `install-service.ps1`, `uninstall-service.ps1`, `verify-installation.ps1` | Brak (jest `sendtestemail.ps1`) | — | N | Skrypty w `deploy/windows/` wołające exe; hasło admina przez `Read-Host -AsSecureString` → stdin procesu | Średnie — nie wolno przekazać hasła w argumentach | Pester (opcjonalnie) |
| 37 | Reguły Windows Firewall (bez Any/Any) | Brak | — | N | `New-NetFirewallRule` per listener, `-Program` + `-LocalPort` + `-RemoteAddress` | Niskie | verify-installation.ps1 |
| **TLS** |||||||
| 38 | TLS SMTP/IMAP/POP3 | `TlsMode` (None/ImplicitTls/StartTls), `Pop3TlsMode`, cert z pliku PEM/PFX, ze Store po thumbprint, self-signed | `Server/CertificateHelper.cs`, `SSCertGenerator.cs`, `TlsMode.cs` | K | Konfiguracja per listener (po #32) | Niskie | Istniejące testy `CertificateHelper` |
| 39 | UI wyboru certyfikatu ze Store (Subject, Issuer, Thumbprint, Expiration, HasPrivateKey) | Tylko pole tekstowe thumbprint w konfiguracji | `CertificateHelper.LoadCertificateWithThumbprint` | N | `CertificatesController` (admin, Windows only) listujący `LocalMachine\My`; walidacja `HasPrivateKey` | Niskie | Unit (mock store) |
| **Audyt i retencja** |||||||
| 40 | Audit Log | Brak (jest Serilog + `ServerLogService` w pamięci) | `Service/ServerLogService.cs` | N | Encja `AuditEvent` + `IAuditService`; nigdy nie loguje haseł/tokenów | Średnie | Unit: brak hasła w payloadzie |
| 41 | Retencja: forever/30–365/custom, limit miejsca, warning/delete oldest | Tylko liczbowo: `NumberOfMessagesToKeep` (domyślnie 100!) i `NumberOfSessionsToKeep` per mailbox | `FakeSmtpServer.TrimMessages`, `appsettings.json` | R+W | Nowa polityka (wiek, rozmiar, tryb); `NumberOfMessagesToKeep` domyślnie wyłączyć (0 = bez limitu) — dziś usuwa dane po 100 wiadomościach | Wysokie (utrata danych przy obecnych domyślnych) | Unit retencji |
| **Bezpieczne domyślne** |||||||
| 42 | External Relay OFF / External Delivery OFF | `RelayOptions.SmtpServer=""` | `appsettings.json`, `RelayOptions.cs` | W | Twarda flaga (#2) | Niskie | Unit |
| 43 | Anonymous IMAP OFF / Anonymous POP3 OFF | IMAP: anonimowy gdy `AuthenticationRequired=false` (domyślnie); POP3: każdy login z dowolnym hasłem | `Imap/SessionHandler.Session_Login`, `Pop3/PassCommand.cs` | W | Zawsze wymagane uwierzytelnienie użytkownika z DB; osobne flagi `ImapAnonymousAllowed`, `Pop3AnonymousAllowed` = false | Wysokie — zmienia zachowanie E2E upstream | E2E IMAP/POP3 |
| 44 | POP3 DELE OFF | `DeleCommand` faktycznie usuwa z DB (`DeleteMessage`) | `Pop3/CommandHandlers/DeleCommand.cs`, `QuitCommand.cs` | W | Flaga `Pop3DeleteEnabled=false` → DELE oznacza tylko w sesji, bez kasowania | Niskie | Unit |
| 45 | Remote HTML / JS w e-mailu BLOCKED | Częściowo (#30) | j.w. | R | j.w. | Średnie | j.w. |
| 46 | Admin Web Binding = 127.0.0.1 | `Urls` = `http://localhost:5000` (localhost może oznaczać też ::1) | `appsettings.json`, `Program.cs` | K | Ustawić `http://127.0.0.1:5000` w domyślnych dla dystrybucji | Niskie | — |
| 47 | Max Message Size 50 MB | `MaxMessageSize` (null = brak limitu), ogłaszany w SIZE | `ServerOptions.MaxMessageSize`, `FakeSmtpServer` | K | Domyślnie 52428800 w dystrybucji | Niskie | Istniejące testy SIZE |
| 48 | SMTP `AllowRemoteConnections=true` domyślnie | Domyślnie nasłuch na wszystkich interfejsach | `appsettings.json` | K | Zostawić dla SMTP (mail sink), ale IMAP/POP3 wymagają auth | Niskie | — |

## Funkcje istniejące, które ograniczamy (kategoria W) — zestawienie

| Funkcja | Stan upstream | Docelowo |
|---|---|---|
| Relay ręczny (`/relay`) | Każdy zalogowany, gdy skonfigurowany | Tylko Admin + flaga `ExternalRelayEnabled` (OFF) |
| Auto-relay (`AutomaticEmails`, `AutomaticRelayExpression`) | Konfigurowalny przez każdego | Tylko Admin + flaga (OFF) |
| Compose/Send/Reply | Każdy, gdy relay skonfigurowany | Tylko Admin + flaga (OFF) |
| Import wiadomości (`PUT /api/messages`), IMAP APPEND | Każdy | Admin (lub User do swojego zakresu — decyzja w ADR) |
| Delete / Delete All / Mark all read | Każdy, cały mailbox | Admin; User — decyzja w ADR (domyślnie brak kasowania) |
| Wyłączanie sanitizacji HTML | Każdy (przycisk + `DisableMessageSanitisation`) | Tylko Admin |
| Edycja ustawień serwera (`POST /api/server`) | Każdy zalogowany | Tylko Admin |
| Logi serwera, sesje | Każdy | Admin (User widzi tylko sesję swojej wiadomości) |
| Swagger UI `/api` | Każdy zalogowany | Zalogowany (opcjonalnie tylko Admin) |
| Skrypty JS (Jint) w walidacji | Każdy (przez ustawienia) | Tylko Admin |
| `RecreateDb`, `DeliverToStdout`, `ExitAfterMessages` | CLI | Bez zmian (CLI = operator) |
| TUI (`--tui`) | Pełny dostęp lokalny | Bez zmian (lokalny operator), udokumentować |

## Mapa małych etapów (propozycja)

Każdy etap = osobny commit/seria commitów, build + testy komponentu, aktualizacja `PROJECT-STATE.md`.

| Etap | Zakres | Główne pliki | Kryterium zakończenia |
|---|---|---|---|
| 1 | Baseline: restore, build, testy upstream (`Huherko.FakeSmtp.Tests`, `Rnwood.SmtpServer.Tests`, `New.LumiSoft.Net.Tests`), zapis wyników i znanych flaky | `PROJECT-STATE.md` | Zapisana lista przechodzących/niestabilnych testów |
| 2 | Testy charakteryzujące obecne luki (test POP3 PASS, IMAP FETCH po ID, `/api/server` ujawnia hasła) — oznaczone jako oczekiwane do zmiany | `Huherko.FakeSmtp.Tests/Server/Pop3`, `Controllers` | Testy dokumentują stan |
| 3a | Encje `AppUser`/`Role` + migracja + `PasswordHasher` | `DbModel/`, `Data/FakeSmtpDbContext.cs`, `Migrations/` | Migracja + unit |
| 3b | Bootstrap admina (CLI stdin + web `/setup` loopback/token), zamknięcie bootstrapu | `Program.cs`, nowy `Service/BootstrapService.cs`, nowy kontroler | Unit + E2E |
| 3c | Cookie login/logout, polityki `Admin`/`User`, `FallbackPolicy` zawsze aktywna, ochrona SignalR i Swagger | `Startup.cs`, `UserValidationService.cs`, ClientApp (login view, router guard) | E2E: brak dostępu bez logowania |
| 4 | Users/Roles API + UI admin, zmiana hasła, `MustChangePassword`; usunięcie haseł z `GET /api/server` | `Controllers/`, `ClientApp/src/components/` | API + E2E |
| 5a | Denormalizacja na `Message`: `EnvelopeFrom`, `HeaderFrom`, domeny, `ClientAddress`, `ListenerId`, `MessageIdHeader`; tabela `MessageRecipient`; backfill | `DbModel/Message.cs`, `MessageConverter.cs`, `FakeSmtpServer.ProcessMessage`, migracja | Unit + test migracji |
| 5b | `LocalEndPoint` w sesji biblioteki SMTP | `smtpserver/Rnwood.SmtpServer/*Session*.cs` | Unit biblioteki |
| 5c | `AccessRule` + `MessageAccessService` (expression builder, OR) | nowy `Server/Access/` | Testy macierzowe reguł |
| 6 | Wpięcie ACL w `MessagesController` (wszystkie `{id}`), `MailboxesController`, `SessionsController`, SignalR | `Controllers/`, `Hubs/` | Testy IDOR |
| 7 | Search z ACL (basic/advanced), liczniki | `MessagesController.GetSummaries`, `messagelist.vue` | Unit + E2E |
| 8 | IMAP: login z DB, wirtualny widok wg ACL, FETCH przez scope | `Server/Imap/SessionHandler.cs`, `ImapServer.cs` | E2E IMAP 2 userów |
| 9 | POP3: realny PASS, ACL, `Pop3DeleteEnabled=false` | `Server/Pop3/CommandHandlers/*` | E2E POP3 |
| 10 | Administration UI (users, reguły, ustawienia, ograniczenie relay/compose) | ClientApp | E2E |
| 11 | `ListenerManager` + walidacja + rollback | `Server/`, nowe encje | Integracyjne |
| 12 | Skrypty PS, firewall, bootstrap w instalatorze | `deploy/windows/` | verify-installation.ps1 |
| 13 | UI certyfikatów ze Store | `CertificatesController`, ClientApp | Unit |
| 14 | Audit, retencja, diagnostyka | `Service/`, `FakeSmtpServer.TrimMessages` | Unit |
| 15 | Pełna regresja + dokumentacja | `docs/` | Wszystkie testy zielone |
| 16 | Branding (tylko UI/teksty) | ClientApp, `appsettings.json` | Licencja/atrybucja zachowane |
