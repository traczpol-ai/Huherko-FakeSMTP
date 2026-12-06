# Konfiguracja

## Źródła ustawień (od najniższego priorytetu)

1. `appsettings.json` obok programu: wartości domyślne (w forku zaostrzone, patrz niżej).
2. `appsettings.json` w katalogu danych: to, co zapisuje panel **Settings** (`POST /api/server`, tylko Administrator).
3. Zmienne środowiskowe `ServerOptions__<Nazwa>`, `RelayOptions__<Nazwa>`.
4. Argumenty wiersza poleceń (`--smtpport=2525`, `--relayenabled` …).

Ustawienie podane z (3) albo (4) jest w panelu zablokowane. `--locksettings` blokuje cały panel ustawień,
`--nousersettings` pomija plik (2) i też blokuje zapis (w upstream ta flaga była ignorowana, naprawione w etapie 10b).

Fork zapisuje część danych w bazie, nie w plikach: konta, reguły ACL, dodatkowe listenery i audyt. Retencja jest
w ustawieniach (ADR-034).

## Bezpieczne wartości domyślne forka

| Ustawienie | Upstream | Fork | Uwagi |
|---|---|---|---|
| Logowanie Web/API/SignalR | wyłączone | **zawsze wymagane** | `WebAuthenticationRequired` ignorowane |
| `Urls` (panel) | `http://localhost:5000` | `http://127.0.0.1:5000` | zdalnie: HTTPS albo reverse proxy |
| `RelayOptions.Enabled` | brak (relay działa po wpisaniu serwera) | `false` | patrz [Relay](relay.md) |
| `MaxMessageSize` | bez limitu | 50 MB (`52428800`) | `0` = bez limitu |
| `NumberOfMessagesToKeep` | 100 (cicho kasuje starsze) | `0` = bez limitu | retencja jawna, audytowana |
| `ImapAllowAnonymous` / `Pop3AllowAnonymous` | każdy login wpuszczany | `false` | tryb deweloperski, tylko odczyt |
| `Pop3DeleteEnabled` | DELE zawsze | `false` | po włączeniu wymaga uprawnienia |
| Sanitizacja HTML | w przeglądarce, wyłączalna przez każdego | na serwerze, wyłączalna tylko przez Administratora | iframe z `sandbox` + CSP |
| `AuditRetentionDays` | — | 365 | 0 = bez limitu albo 30–3650 |

Bez zmian względem upstream (świadomie, to serwer przechwytujący pocztę): SMTP przyjmuje pocztę bez
uwierzytelnienia (`AuthenticationRequired=false`), listenery SMTP/IMAP/POP3 słuchają na wszystkich interfejsach
(`AllowRemoteConnections=true`), domyślny IMAP i POP3 bez TLS. Ochronę sieciową zapewniają zapora (instalator
tworzy reguły tylko dla `LocalSubnet` albo podanych adresów) i listenery z TLS.

## Najważniejsze opcje

| Opcja (`ServerOptions`) | CLI | Znaczenie |
|---|---|---|
| `Urls` | `--urls=` | adresy panelu WWW |
| `Port`, `BindAddress`, `AllowRemoteConnections`, `DisableIPv6`, `TlsMode` | `--smtpport=`, `--bindaddress=`, `--allowremoteconnections`, `--disableipv6`, `--tlsmode=` | listener domyślny SMTP |
| `ImapPort` | `--imapport=` | listener domyślny IMAP (puste = wyłączony) |
| `Pop3Port`, `Pop3TlsMode`, `Pop3SecureConnectionRequired` | `--pop3port=`, `--pop3tlsmode=`, `--pop3secureconnectionrequired` | listener domyślny POP3; bez TLS z `SecureConnectionRequired` USER/PASS są odrzucane |
| `TlsCertificate`, `TlsCertificatePrivateKey`, `TlsCertificateStoreThumbprint` | `--tlscertificate=` … | certyfikat wspólny dla wszystkich listenerów z TLS |
| `TlsManagedCertificate` | — (ustawia tylko panel) | certyfikat wgrany w panelu administratora; ma pierwszeństwo przed powyższymi, patrz [Certyfikat TLS w panelu](certyfikat-tls.md) |
| `ImapAllowAnonymous`, `Pop3AllowAnonymous`, `Pop3DeleteEnabled` | `--imapallowanonymous`, `--pop3allowanonymous`, `--pop3deleteenabled` | tylko konfiguracja/CLI, celowo nie w panelu |
| `MaxMessageSize` | `--maxmessagesize=` | bajty, egzekwowane przez SIZE i DATA |
| `NumberOfMessagesToKeep`, `MessageRetentionDays`, `MessageRetentionMaxStorageMb`, `MessageRetentionOverflowAction`, `AuditRetentionDays`, `RetentionCheckIntervalMinutes` | `--messagestokeep=`, `--messageretentiondays=`, `--auditretentiondays=` | patrz [Audyt i retencja](audyt.md) |
| `DisableMessageSanitisation` | `--disablemessagesanitisation` | działa tylko dla Administratora |
| `LockSettings` | `--locksettings` | panel Settings tylko do odczytu |
| `Users` | `--user=login=hasło` | **przestarzałe**, tylko SMTP AUTH dla loginów spoza bazy (hasła w pliku jawnym tekstem, ostrzeżenie w diagnostyce). SMTP AUTH, IMAP, POP3 i Web używają kont z bazy (O3, ADR-040) |

| Opcja (`ClientOptions`) | CLI | Znaczenie |
|---|---|---|
| `PageSize`, `AutoViewNewMessages`, `DarkMode` | — | wartości domyślne panelu dla nowych przeglądarek |
| `InvertPreviewInDarkMode` | — | `true` (domyślnie): w trybie ciemnym podgląd wiadomości ma odwrócone kolory; `false` = prawdziwe kolory ([szczegóły](funkcje-z-upstream.md)) |

| Opcja (`RelayOptions`) | CLI | Znaczenie |
|---|---|---|
| `Enabled` | `--relayenabled` | zgoda na jakąkolwiek wysyłkę na zewnątrz |
| `SmtpServer`, `SmtpPort`, `TlsMode`, `Login`, `Password` | `--relaysmtpserver=` … | serwer relay używany przez reguły bez własnego serwera |
| `AutomaticEmails`, `AutomaticRelayExpression` | `--relayautomaticallyemails=` | **ignorowane** (ADR-048): co wychodzi, decydują reguły relay w panelu ([relay.md](relay.md)) |

## Komendy specjalne programu

| Komenda | Działanie |
|---|---|
| `--bootstrap-admin --admin-user <login>` | tworzy pierwszego administratora (hasło ze stdin) i kończy |
| `--deployment-info` | JSON z listenerami, URL-ami panelu, stanem bootstrapu i relay (bez sekretów), używany przez skrypty Windows |
| `--service` | praca jako usługa Windows |
| `--baseappdatapath=<katalog>` | katalog danych |

Pełna lista: `Huherko.FakeSmtp --help`.

## Routing do mailboxów a ACL

Upstreamowe mailboxy (`Mailboxes`, routing po odbiorcy, nagłówkach, źródle) dalej decydują, **gdzie** trafia kopia
wiadomości. **Kto** ją widzi, decydują reguły ACL użytkownika (patrz [Role i ACL](role-i-acl.md)), niezależnie od
mailboxa. Administrator widzi wszystkie mailboxy.
