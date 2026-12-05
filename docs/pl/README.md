# Huherko FakeSMTP: dokumentacja

Huherko FakeSMTP to wieloużytkownikowy serwer pocztowy do testów (mail sink) z kontrolą dostępu, oparty na
projekcie [smtp4dev](https://github.com/rnwood/smtp4dev) (licencja BSD 3-Clause, `LICENSE.md` w katalogu głównym
i w każdej paczce). Autorzy smtp4dev nie odpowiadają za tę wersję i jej nie popierają. Nazwę zmieniono tylko
w tekstach widocznych dla użytkownika (etap 16, ADR-044); nazwy techniczne (usługa Windows `Smtp4dev`, Event Log,
katalog danych, plik `Rnwood.Smtp4dev.exe`, namespace) zostały bez zmian.


Fork `rnwood/smtp4dev` (baza upstream `efbf4b29`) z kontami użytkowników, rolami, regułami dostępu do wiadomości
(ACL) egzekwowanymi w Web/API, IMAP, POP3 i SignalR, dynamicznymi listenerami, kontrolą relay, bezpiecznym
renderowaniem HTML, dziennikiem audytu i wdrożeniem jako usługa Windows. Dokumentacja upstream (po angielsku)
zostaje w `docs/`; tutaj opisane jest to, co fork zmienia lub dodaje.

| Dokument | Dla kogo | Zawartość |
|---|---|---|
| [Instalacja i pierwsze uruchomienie](instalacja.md) | administrator | wymagania, uruchomienie, pierwszy administrator, katalog danych, aktualizacja |
| [Konfiguracja](konfiguracja.md) | administrator | źródła ustawień, bezpieczne wartości domyślne, najważniejsze opcje, CLI i zmienne środowiskowe |
| [Role, użytkownicy i reguły ACL](role-i-acl.md) | administrator, użytkownik | model ról, uprawnienia, typy reguł, semantyka dopasowania, IMAP/POP3 |
| [Listenery](listenery.md) | administrator | domyślne i dodatkowe listenery SMTP/IMAP/POP3, TLS, rollback |
| [Relay i wysyłka](relay.md) | administrator | flaga zgody, co blokuje, jak włączyć |
| [Audyt, retencja i diagnostyka](audyt.md) | administrator | dziennik audytu, retencja wiadomości i audytu, diagnostyka |
| [Wdrożenie Windows (PowerShell 7+)](wdrozenie-windows.md) | administrator | usługa, konto usługi, zapora, weryfikacja, aktualizacja |
| [Ręczny test na Windows](windows-test-reczny.md) | administrator, tester | lista kroków i oczekiwanych wyników na prawdziwym Windows (O6) |
| [Znane ograniczenia](ograniczenia.md) | wszyscy | czego fork świadomie nie robi albo jeszcze nie robi |
| [Raport bezpieczeństwa](raport-bezpieczenstwa.md) | właściciel, audytor | luki upstream i ich stan, model zagrożeń, testy, otwarte sprawy |

Dokumenty projektowe (decyzje, historia etapów, analiza luk) są w `docs/customization/`:
`ARCHITECTURE-DECISIONS.md` (ADR-001…), `PROJECT-STATE.md`, `GAP-ANALYSIS.md`, `BASELINE.md`, `UPSTREAM-STRATEGY.md`.
