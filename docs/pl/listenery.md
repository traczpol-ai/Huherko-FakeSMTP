# Listenery SMTP, IMAP i POP3

Listener = protokół + adres + port + tryb TLS. Zakładka **Listeners** (tylko Administrator) i API
`api/admin/listeners`.

## Listenery domyślne

Po jednym na protokół, wyliczane na bieżąco z ustawień (`Port`/`TlsMode`, `ImapPort`, `Pop3Port`/`Pop3TlsMode`,
`BindAddress`, `AllowRemoteConnections`, `DisableIPv6`). W zakładce oznaczone „Settings” i tylko do odczytu;
zmienia się je w Settings, CLI albo zmiennych środowiskowych. Nie są zapisane w bazie (świadome odstępstwo od
ADR-010: jedno źródło prawdy, `--smtpport` dalej działa). Domyślny IMAP nie ma TLS (jak upstream); można go
wyłączyć pustym `ImapPort`. Domyślnego SMTP nie da się wyłączyć.

**Ostrzeżenie o haśle bez TLS (O5, ADR-041).** Każdy włączony listener IMAP/POP3, który słucha poza loopback
i przyjmuje logowanie bez szyfrowania, daje ostrzeżenie w logu przy starcie i w zakładce Diagnostics:
`... accepts passwords without TLS from the network`. Dotyczy trybu TLS `None` oraz domyślnego POP3 ze
`StartTls`, gdy `Pop3SecureConnectionRequired=false` (klient może nie włączyć STARTTLS). Listener tylko na
127.0.0.1/::1 nie jest zgłaszany. Ostrzeżenie znika po dodaniu listenera z TLS i wyłączeniu domyślnego, po
zmianie adresu na loopback albo po wymuszeniu szyfrowania.

## Listenery dodatkowe

Zapisane w bazie, tworzone w panelu:

| Pole | Zasady |
|---|---|
| Nazwa | wymagana, unikalna (bez rozróżniania wielkości liter), ≤ 64 znaki |
| Protokół | SMTP, IMAP, POP3 |
| Adres | literał IP: `0.0.0.0`/`::` (wszystkie), loopback albo adres przypisany do tej maszyny; bez nazw hostów |
| Port | 1–65535, bez konfliktu z innym włączonym listenerem (także domyślnym); `0.0.0.0` koliduje z każdym adresem na tym porcie |
| TLS | `None`, `StartTls`, `ImplicitTls`; certyfikat wspólny z ustawień (plik, magazyn certyfikatów albo self-signed) |
| Włączony | wyłączony listener nie trzyma portu |

Każdy listener ma te same zasady logowania i ACL co domyślny. IMAP z TLS na osobnym porcie to zalecany sposób,
żeby hasła kont nie szły otwartym tekstem.

## Zmiana bez ryzyka (rollback)

- „Check” waliduje i robi próbny `bind()` bez zmian.
- Zapis: start nowej instancji → stop starej → zapis do bazy. Gdy nowa konfiguracja używa tego samego portu: stop
  starej → start nowej → przy błędzie ponowny start starej. Błąd startu = `409 StartFailed` z opisem
  (np. `AddressAlreadyInUse`) i informacją „poprzednia konfiguracja działa dalej”; baza bez zmian.
- Wersja (`expectedVersion`) chroni przed równoległą edycją dwóch administratorów.
- Stan (`Running`, `Stopped`, `Disabled`, `Failed`, ostatni błąd, faktyczne punkty nasłuchu) widać w tabeli
  i w zakładce Diagnostics.

## Reguła ACL `SMTP_LISTENER`

Dopasowuje port (i adres), na który klient SMTP faktycznie się połączył, zapisany na wiadomości. W edytorze reguł
jest lista wyboru listenerów SMTP. Zmiana portu listenera nie przenosi starych wiadomości (świadomie).

## Zapora (Windows)

Usługa nie zmienia zapory sama. Po zmianie listenerów uruchom `update-firewall-rules.ps1`
(patrz [Wdrożenie Windows](wdrozenie-windows.md)); `verify-installation.ps1` zgłasza brak reguły jako FAIL.

## Ograniczenia

- Zmiana ustawień serwera restartuje wszystkie instancje SMTP i IMAP; POP3 (jak upstream) nie obserwuje zmian
  ustawień — restart przyciskiem stop/start albo usługi.
- Jeden certyfikat dla wszystkich listenerów (UI certyfikatów ze Store, etap 13, pominięte decyzją właściciela).
