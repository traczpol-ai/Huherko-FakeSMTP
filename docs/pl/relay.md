# Relay i wysyłka na zewnątrz

Huherko FakeSMTP domyślnie niczego nie wysyła poza siebie. Jedna flaga **`RelayOptions.Enabled`** (domyślnie `false`)
obejmuje wszystkie drogi wysyłki, bo w Huherko FakeSMTP to ten sam serwer relay:

- auto-relay (`AutomaticEmails`, `AutomaticRelayExpression`),
- ręczny relay wiadomości (`POST api/messages/{id}/relay`),
- odpowiedź i nowa wiadomość (Reply/Compose, `send`).

## Egzekwowanie

1. Relay sprawdza zgodę jako pierwszą rzecz, przed dopasowaniem adresów i przed uruchomieniem skryptu
   auto-relay. Zablokowany relay nie jest zapisywany jako błąd wiadomości.
2. Wysyłka (Reply/Compose) bez zgody kończy się błędem.
3. Fabryka klienta SMTP relay zwraca `null` bez zgody, więc żaden kod nie połączy się z relay obejściem.

API dla Administratora zwraca `409` „External relay and delivery are disabled” ze wskazówką „Settings > Message
Relay”. User nie ma dostępu do tych endpointów w ogóle (`403`).

## Jak włączyć

- Panel: Settings → **Message Relay** → „Allow external relay and delivery” (zapis wymaga potwierdzenia), plus
  „Configure relay SMTP server”. Pasek górny Administratora pokazuje `External relay: OFF/ON`.
- CLI `--relayenabled`, zmienna `RelayOptions__Enabled=true` (wtedy w panelu zablokowane).

Zgoda bez wpisanego serwera nic nie wysyła („not configured”). Każde włączenie/wyłączenie jest w audycie
(`settings.relay.enabled_changed`), a Diagnostics i `verify-installation.ps1` ostrzegają, gdy relay
jest włączony.

## Uwagi

- Hasło relay (`RelayPassword`) nigdy nie jest zwracane przez API (także Administratorowi); puste pole przy
  zapisie = „bez zmian”.
- TUI (`--tui`) nie ma przełącznika zgody (zachowuje bieżący stan).
