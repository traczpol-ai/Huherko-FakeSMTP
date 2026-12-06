# Audyt, retencja i diagnostyka

## Dziennik audytu

Tabela `AuditEvents` w bazie. Odczyt tylko dla Administratora: zakładka **Audit** i `GET api/admin/audit`
(filtry: daty, kategoria, akcja, wynik, aktor, cel, IP, tekst; szczegóły wpisu; eksport CSV do 50 000 wierszy).
Nie ma API zapisu ani usuwania.

Każdy wpis: czas UTC, kategoria, akcja, wynik (`Success`/`Failure`/`Denied`), aktor (ID i login), kanał
(`Web`/`API` (token, ADR-042)/`IMAP`/`POP3`/`SMTP`/`CLI`/`System`), IP źródłowe, cel (typ, ID, nazwa), szczegóły JSON.

| Obszar | Akcje |
|---|---|
| Logowanie | `auth.login.succeeded`, `auth.login.failed`, `auth.login.locked`, `auth.lockout`, `auth.logout`, `auth.password.changed`, `auth.password.change_failed`, `auth.bootstrap.admin_created` |
| Użytkownicy | `user.created`, `user.updated`, `user.password_reset`, `user.unlocked`, `user.deleted` (także odmowy) |
| ACL | `acl.rules.replaced` (dodane/usunięte `TYP=wartość`) |
| Tokeny API | `api_token.created`, `api_token.revoked`, `api_token.denied` (powód; tylko znany token, najwyżej raz na godzinę) |
| Listenery | `listener.created`, `listener.updated`, `listener.deleted` (także nieudane starty) |
| Ustawienia | `settings.updated` (wartości tylko z białej listy, sekrety jako „zmienione”), `settings.relay.enabled_changed`, `settings.tls_certificate.replaced` / `.restored` (temat, odcisk, ważność; bez hasła PFX) |
| Wiadomości | `message.deleted` (Web, IMAP, POP3), `message.deleted_all`, `message.folder_deleted`, `message.relayed`, `message.retention_purged`, `message.storage_limit_exceeded` |
| Audyt | `audit.retention_purged`, `audit.exported` |

**Bez sekretów:** szczegóły z kluczami wyglądającymi na sekret (`pass`, `secret`, `token`, `hash`, `key`, `cookie`…)
są odrzucane już w kodzie; hasła nigdy nie trafiają do audytu.

**Append-only:** triggery SQLite blokują każdy `UPDATE` i każdy `DELETE` poza retencją audytu (która sama zostawia
wpis). To chroni przed błędami i kodem aplikacji, **nie** przed kimś z dostępem do pliku bazy; łańcucha hashy nie ma.
Błąd zapisu audytu nie przerywa operacji, jest liczony i widoczny w Diagnostics.

Czytanie wiadomości nie jest audytowane (świadomie: wolumen; widoczność kontroluje ACL).

## Retencja

Zakładka **Retention** w Settings (Administrator), wartości w ustawieniach:

| Ustawienie | Domyślnie | Znaczenie |
|---|---|---|
| `MessageRetentionDays` | 0 | usuwaj wiadomości starsze niż N dni (0 = bez limitu, ≤ 3650) |
| `MessageRetentionMaxStorageMb` | 0 | limit rozmiaru wiadomości w MB (0 = bez limitu) |
| `MessageRetentionOverflowAction` | `WarnOnly` | po przekroczeniu: tylko ostrzeżenie albo `DeleteOldest` |
| `NumberOfMessagesToKeep` | 0 | limit liczby (upstream: 100, cicho kasował) |
| `AuditRetentionDays` | 365 | 0 = bez limitu albo 30–3650 |
| `RetentionCheckIntervalMinutes` | 60 | 1–1440; pierwszy przebieg minutę po starcie |

Każdy przebieg, który coś usunął albo wykrył przekroczenie, jest w audycie (z liczbą wiadomości). Ręczne
uruchomienie: Diagnostics → „Run retention now” (`POST api/admin/diagnostics/retention/run`).

## Diagnostyka

Zakładka **Diagnostics** (`GET api/admin/diagnostics`, tylko Administrator): wersja, baza (rozmiar, oczekujące
migracje), liczby wiadomości i użytkowników, zablokowane konta, stan retencji, audyt (liczba, najstarszy wpis,
błędy zapisu), stan listenerów, relay i ostrzeżenia (relay włączony, anonimowy IMAP/POP3, brak retencji audytu,
przekroczony limit miejsca). `POST integrity-check` uruchamia `PRAGMA quick_check`. Raport nie zawiera sekretów.
