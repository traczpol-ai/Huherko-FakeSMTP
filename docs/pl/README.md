# Huherko FakeSMTP: dokumentacja

Huherko FakeSMTP to wieloużytkownikowy serwer pocztowy do testów (mail sink) z kontrolą dostępu: konta użytkowników,
role, reguły dostępu do wiadomości (ACL) egzekwowane w Web/API, IMAP, POP3 i SignalR, tokeny API, dynamiczne
listenery, kontrola relay, bezpieczne renderowanie HTML, dziennik audytu i wdrożenie jako usługa Windows
(`HuherkoFakeSMTP`, plik `Huherko.FakeSmtp.exe`).

Licencja i pochodzenie: program powstał na bazie projektu smtp4dev (licencja BSD 3-Clause, pełny tekst
w [`LICENSE.md`](../../LICENSE.md), dołączany do każdej paczki). Autorzy smtp4dev nie odpowiadają za tę wersję
i jej nie popierają.

| Dokument | Dla kogo | Zawartość |
|---|---|---|
| [Instalacja i pierwsze uruchomienie](instalacja.md) | administrator | wymagania, uruchomienie, pierwszy administrator, katalog danych, aktualizacja |
| [Konfiguracja](konfiguracja.md) | administrator | źródła ustawień, bezpieczne wartości domyślne, najważniejsze opcje, CLI i zmienne środowiskowe |
| [Role, użytkownicy i reguły ACL](role-i-acl.md) | administrator, użytkownik | model ról, uprawnienia, typy reguł, semantyka dopasowania, IMAP/POP3 |
| [Listenery](listenery.md) | administrator | domyślne i dodatkowe listenery SMTP/IMAP/POP3, TLS, rollback |
| [Certyfikat TLS w panelu](certyfikat-tls.md) | administrator | podgląd certyfikatu, wymiana pliku PFX z Web UI, kolejność źródeł, API |
| [Relay i wysyłka](relay.md) | administrator | flaga zgody, reguły relay (nadawca, odbiorca, IP i nazwa serwera, serwer docelowy), jak włączyć |
| [Wysyłka przez API, import, zaznaczanie wielu, tryb ciemny](funkcje-z-upstream.md) | administrator, użytkownik, automatyzacja | własne nagłówki i surowy EML w API, import do folderu, hurtowe usuwanie i relay, kolory podglądu |
| [Audyt, retencja i diagnostyka](audyt.md) | administrator | dziennik audytu, retencja wiadomości i audytu, diagnostyka |
| [Wdrożenie Windows (PowerShell 7+)](wdrozenie-windows.md) | administrator | usługa, konto usługi, zapora, weryfikacja, aktualizacja |
| [Instalator MSI](instalator-msi.md) | administrator, MDM | kreator, cicha instalacja (Intune, GPO, SCCM), właściwości, kody błędów, aktualizacja, podpisywanie |
| [Ręczny test na Windows](windows-test-reczny.md) | administrator, tester | lista kroków i oczekiwanych wyników na prawdziwym Windows (O6) |
| [Znane ograniczenia](ograniczenia.md) | wszyscy | czego fork świadomie nie robi albo jeszcze nie robi |
| [Raport bezpieczeństwa](raport-bezpieczenstwa.md) | właściciel, audytor | luki upstream i ich stan, model zagrożeń, testy, otwarte sprawy |

Dokumenty projektowe (decyzje, historia etapów, analiza luk) są w `docs/customization/`:
`ARCHITECTURE-DECISIONS.md` (ADR-001…), `PROJECT-STATE.md`, `GAP-ANALYSIS.md`, `BASELINE.md`, `UPSTREAM-STRATEGY.md`.
