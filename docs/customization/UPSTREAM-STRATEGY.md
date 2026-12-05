# UPSTREAM-STRATEGY — utrzymanie zgodności z rnwood/smtp4dev

## Remotes i gałęzie

| Element | Wartość |
|---|---|
| `upstream` | `https://github.com/rnwood/smtp4dev.git` (tylko fetch; **nigdy push**) |
| `origin` | własny fork (do ustawienia przez właściciela: `git remote add origin <url-forka>`) |
| Gałąź integracyjna | `feature/multi-user-access-control` |
| Lokalne `master` | lustro `upstream/master`, bez własnych commitów |
| Punkt bazowy | `efbf4b29` (`3.17.0-ci20261121105-1-gefbf4b29`) |

Zabezpieczenie przed przypadkowym push do upstream:
```bash
git remote set-url --push upstream DISABLED
```

## Synchronizacja z upstream

Rekomendacja: **merge** (nie rebase) `upstream/master` do gałęzi integracyjnej, co milestone lub przy ważnej poprawce bezpieczeństwa.

```bash
git fetch upstream
git checkout master && git merge --ff-only upstream/master
git checkout feature/multi-user-access-control
git merge --no-ff upstream/master -m "chore: merge upstream master <short-sha>"
# build + testy komponentów + pełna regresja
```

Rebase tylko dopóki gałąź nie jest współdzielona.

## Zasady minimalizacji konfliktów

1. **Nowy kod w nowych plikach/katalogach**: `Huherko.FakeSmtp/Server/Access/`, `Server/Identity/`, `Server/Listeners/`, `Server/Audit/`, `Controllers/Admin/`, `ClientApp/src/components/admin/`, `deploy/windows/`, `docs/customization/`.
2. **W plikach upstream tylko punkty wpięcia** (rejestracja DI, wywołanie serwisu, atrybut `[Authorize]`), bez reformatowania i porządków stylistycznych.
3. **Migracje EF**: własne migracje z prefiksem czasu późniejszym niż ostatnia upstream; nazwa z prefiksem `Custom_` (np. `20261204120000_Custom_AddAppUsers`). Po merge upstream z nową migracją — regenerować tylko `FakeSmtpDbContextModelSnapshot.cs` (konflikt oczekiwany, rozwiązywany przez `dotnet ef migrations add` na pustej zmianie lub ręczne scalenie), testy `DBMigrations` muszą przejść.
4. **Domyślne ustawienia**: nie edytować `appsettings.json` upstream tam, gdzie da się użyć osobnego pliku/profilu dystrybucji; zmiany domyślnych wartości opisane w `GAP-ANALYSIS.md`.
5. **Nazwy zmienione (ADR-045):** projekty, namespace, usługa i katalogi mają nazwy Huherko FakeSMTP. Po scaleniu upstream nowe pliki trzeba przenieść do katalogów `Huherko.FakeSmtp*` i zamienić namespace według mapy nazw z ADR-045.
6. **Biblioteka SMTP** (`smtpserver/`): zmiany ogólnie użyteczne (np. `LocalEndPoint` w sesji) robić tak, aby mogły trafić do upstream jako osobny, mały PR — **tylko po wyraźnym poleceniu właściciela**.
7. Każdy commit w konwencji Conventional Commits (wymóg upstream).

## Kandydaci do zgłoszenia upstream (tylko na polecenie właściciela)

| Zmiana | Uzasadnienie |
|---|---|
| POP3 `PASS` weryfikuje hasło | Błąd bezpieczeństwa także w upstream |
| `GET /api/server` nie zwraca haseł | j.w. |
| IMAP FETCH przez mailbox sesji | j.w. |
| `iframe sandbox` + CSP dla HTML | Wzmocnienie ogólne |
| `LocalEndPoint` w `ISession` biblioteki SMTP | Ogólnie przydatne |

Uwaga: upstream wymaga podpisania CLA (`CLA.md`) przed przyjęciem PR. Nie tworzymy PR ani nie wysyłamy zmian do upstream bez wyraźnego polecenia właściciela.

## Licencja i atrybucja

- smtp4dev: licencja BSD-3-Clause (`LICENSE.md`, „Copyright (c) 2009-2018, smtp4dev project contributors”). Zachowujemy plik, nagłówki i informację o pochodzeniu w dokumentacji i w oknie „About”/wersji. Klauzula 3: nie używamy nazwy „smtp4dev” ani nazwisk autorów do promowania produktu pochodnego bez zgody — istotne przy brandingu.
- `smtpserver/LICENSE.md` — BSD-3-Clause (Rnwood.SmtpServer project contributors).
- `imapserver/New.LumiSoft.Net/license.txt` — licencja LumiSoft; zachować bez zmian.
- Zależności npm/NuGet — licencje bez zmian; przy dystrybucji binarnej dołączyć listę licencji (third-party notices).
- Plik `docs/customization/NOTICE` (do dodania przy brandingu): „Produkt oparty na smtp4dev (https://github.com/rnwood/smtp4dev), BSD-3-Clause”.

## Śledzenie zmian upstream istotnych dla nas

Przy każdej synchronizacji przejrzeć zmiany w: `Startup.cs`, `UserValidationService.cs`, `Controllers/*`, `Data/*`, `DbModel/*`, `Migrations/*`, `Server/Imap/*`, `Server/Pop3/*`, `Server/FakeSmtpServer.cs`, `ClientApp/src/components/messageviewhtml.vue`, `settingsdialog.vue`.

```bash
git diff --stat <ostatni-merge>..upstream/master -- Huherko.FakeSmtp/Startup.cs Huherko.FakeSmtp/Controllers Huherko.FakeSmtp/Data Huherko.FakeSmtp/DbModel Huherko.FakeSmtp/Migrations Huherko.FakeSmtp/Server
```
