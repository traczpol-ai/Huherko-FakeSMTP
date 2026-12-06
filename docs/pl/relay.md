# Relay i wysyłka na zewnątrz

Huherko FakeSMTP domyślnie niczego nie wysyła poza siebie. Wiadomość może wyjść na zewnątrz tylko wtedy, gdy
spełnione są **oba** warunki:

1. administrator włączył relay (**`RelayOptions.Enabled`**, domyślnie `false`),
2. wiadomość pasuje do **reguły relay** zdefiniowanej przez administratora w zakładce **Relay rules**.

**Nie ma żadnych reguł domyślnych.** Jeśli administrator nie zdefiniuje reguł, żadna wiadomość nie wychodzi, także
przy włączonym relay i skonfigurowanym serwerze SMTP. Dotyczy to wszystkich dróg wysyłki:

- automatycznego przekazywania wiadomości odebranych przez SMTP,
- ręcznego relay wiadomości (`POST api/messages/{id}/relay`),
- odpowiedzi i nowej wiadomości (Reply/Compose, `send`).

Dawne ustawienia upstream **Auto-Relay Recipients** (`AutomaticEmails`, `--relayautomaticallyemails`) i **Auto relay
expression** (`AutomaticRelayExpression`) są **ignorowane**. Jeśli są ustawione, serwer zapisuje ostrzeżenie przy
starcie, a zakładka Relay rules pokazuje komunikat. Odpowiadające im zachowanie trzeba odtworzyć regułami.

## Reguły relay

Zakładka **Relay rules** (`#/relay-rules`), tylko dla roli Administrator. Reguła ma:

| Pole | Znaczenie |
|------|-----------|
| Nazwa | opis dla administratora |
| Włączona | wyłączona reguła zostaje zapisana, ale nie działa |
| Akcja | **Forward** — wyślij do odbiorcy; **Redirect** — wyślij na podane adresy zamiast do odbiorcy; **Block** — nie wysyłaj (wyjątek od reguł niżej) |
| Zakres | **Automatic** — wiadomości odebrane przez SMTP; **Manual** — Relay, Reply i Compose administratora; **Both** — oba |
| Serwer docelowy | adres IP albo nazwa DNS serwera SMTP, port (domyślnie 25) i tryb TLS (domyślnie Auto); puste = serwer z Settings → Message Relay |
| Warunki | co najmniej jeden (lista poniżej) |

### Warunki

| Typ (API) | W panelu | Z czym jest porównywany |
|-----------|----------|-------------------------|
| `SENDER_EMAIL` | Sender address | nadawca z koperty (MAIL FROM) **lub** z nagłówka From |
| `SENDER_DOMAIN` | Sender domain | domena nadawcy z koperty **lub** z nagłówka From |
| `RECIPIENT_EMAIL` | Recipient address | odbiorca, dla którego zapada decyzja |
| `RECIPIENT_DOMAIN` | Recipient domain | domena tego odbiorcy |
| `SOURCE_IP` | Sending server IP | adres IP serwera, który połączył się z Huherko FakeSMTP |
| `SOURCE_HOST` | Sending server name (EHLO) | nazwa podana przez ten serwer w HELO/EHLO |
| `RELAY_HOST` | Intermediate server name (Received) | dowolna nazwa serwera z nagłówków `Received` (`from …`, nazwa w nawiasie, `by …`) |
| `RELAY_IP` | Intermediate server IP (Received) | dowolny adres IP z nagłówków `Received` |

Wartości:

- adresy i domeny są normalizowane tak samo jak w regułach dostępu (małe litery, Unicode zamiast Punycode),
- domeny i nazwy serwerów: dokładnie (`example.com`) albo poddomeny (`*.example.com` — pasuje `mx.example.com`,
  nie pasuje `example.com`),
- adresy IP: pojedynczy adres (`192.0.2.10`, `2001:db8::1`) albo podsieć CIDR (`10.0.0.0/8`).

### Jak zapada decyzja

1. Dla każdego odbiorcy osobno (przy odbiorze: odbiorcy z koperty dostarczeni do tej kopii wiadomości; przy ręcznej
   wysyłce: każdy podany adres) reguły są sprawdzane **od góry do dołu**.
2. Reguła pasuje, gdy pasują **wszystkie typy** jej warunków; kilka warunków **tego samego typu** to alternatywa
   (np. dwie domeny nadawcy).
3. **Pierwsza** włączona, pasująca reguła o właściwym zakresie decyduje (Forward, Redirect albo Block).
4. **Żadna reguła nie pasuje = wiadomość nie wychodzi.**

Ręczna wysyłka (Relay na podane adresy, Reply, Compose) jest dozwolona tylko wtedy, gdy **każdy** adres trafia na
regułę **Forward** z zakresem Manual albo Both; w przeciwnym razie cała wysyłka jest odrzucona (`409` „Blocked by
relay rules” z listą adresów). Relay wiadomości bez podanych adresów działa jak przy odbiorze, ale z regułami Manual.

Nowa wiadomość i odpowiedź z panelu nie mają serwera nadawcy ani nagłówków `Received`, więc warunki `SOURCE_*` i
`RELAY_*` do nich nie pasują.

### Serwer docelowy

Reguła Forward albo Redirect może wskazać własny serwer SMTP: adres IP (`192.0.2.25`, `2001:db8::25`) albo nazwę
DNS (`smtp.partner.example`), port 1–65535 i tryb TLS (`None`, `Auto`, `SslOnConnect`, `StartTls`,
`StartTlsWhenAvailable`). Nazwa jest zapisywana w ASCII (Punycode). Login i hasło z Settings → Message Relay należą
do serwera z ustawień, więc połączenie z serwerem z reguły jest **bez uwierzytelnienia**.

Reguła bez własnego serwera używa serwera z ustawień. Gdy w ustawieniach nie ma serwera: przy odbiorze taka
wiadomość nie wychodzi (ostrzeżenie w logu), a ręczna wysyłka kończy się `409` „not configured”. Reguły z własnym
serwerem działają także bez serwera w ustawieniach.

### Test reguł

Pod listą reguł jest panel **Test rules**: podajesz nadawcę, odbiorców, IP i nazwę serwera wysyłającego, nagłówki
`Received` i tryb, a panel pokazuje dla każdego odbiorcy pasującą regułę, wynik i serwer — dla reguł widocznych na
ekranie, także niezapisanych. Nic nie jest wysyłane. API: `POST api/admin/relay-rules/test` (także z `messageId`
wiadomości z bazy).

## API

Tylko z sesji przeglądarki administratora (jak reguły dostępu; token API nie wystarcza):

- `GET api/admin/relay-rules` — reguły, wersja, stan relay, serwer z ustawień,
- `PUT api/admin/relay-rules` — zastępuje całą listę: `{ "expectedVersion": "...", "rules": [ { "name", "isEnabled",
  "action", "scope", "redirectTo": [], "targetHost", "targetPort", "targetTlsMode", "conditions": [ { "type", "value" } ] } ] }`;
  kolejność listy = kolejność sprawdzania; pusta lista usuwa wszystkie reguły; błędy `400` z nazwą pola
  (np. `rules[0].conditions[1].value`); nieaktualna wersja = `409`,
- `POST api/admin/relay-rules/test`, `GET api/admin/relay-rules/types`.

Każdy zapis jest w audycie (`settings.relay.rules_replaced`, z listą dodanych i usuniętych reguł).

## Egzekwowanie

1. Bez zgody (`Enabled = false`) relay nie sprawdza nawet reguł; zablokowany relay nie jest zapisywany jako błąd
   wiadomości.
2. Bez reguł albo bez pasującej reguły nic nie jest wysyłane; decyzja dla każdego odbiorcy trafia do logu
   (`Relay rule decision …`).
3. Fabryka klienta SMTP relay zwraca `null` bez zgody, więc żaden kod nie połączy się z relay obejściem.

API dla Administratora zwraca `409` „External relay and delivery are disabled” (brak zgody) albo „Blocked by relay
rules” (brak reguł lub adres niedozwolony). User nie ma dostępu do tych endpointów w ogóle (`403`).

## Relay wielu wiadomości i surowy EML (ADR-049)

Relay zaznaczonych wiadomości (`POST /api/messages/bulk/relay`) i wysyłka gotowego pliku `.eml`
(`POST /api/messages/send/raw`) przechodzą przez te same reguły co pojedynczy relay i Compose; przy surowym EML
każdy nadawca (koperta, `From`, `Sender`) jest sprawdzany osobno. Szczegóły:
[funkcje-z-upstream.md](funkcje-z-upstream.md).

## Jak włączyć

- Panel: Settings → **Message Relay** → „Allow external relay and delivery” (zapis wymaga potwierdzenia), opcjonalnie
  „Configure relay SMTP server”; potem zakładka **Relay rules**. Pasek górny Administratora pokazuje
  `External relay: OFF/ON`.
- CLI `--relayenabled`, zmienna `RelayOptions__Enabled=true` (wtedy w panelu zablokowane). Reguły są w bazie, ustawia
  je tylko panel albo API.

Każde włączenie/wyłączenie jest w audycie (`settings.relay.enabled_changed`), a Diagnostics i
`verify-installation.ps1` ostrzegają, gdy relay jest włączony.

## Uwagi

- Hasło relay (`RelayPassword`) nigdy nie jest zwracane przez API (także Administratorowi); puste pole przy
  zapisie = „bez zmian”.
- Nagłówki `Received`, nazwę z EHLO i nagłówek From ustawia nadawca, więc można je podrobić. Do zaufanych źródeł
  używaj `SOURCE_IP`; pozostałe warunki traktuj jako wygodę, nie zabezpieczenie.
- TUI (`--tui`) nie ma przełącznika zgody ani reguł; pole auto-relay w TUI nie ma już znaczenia.
