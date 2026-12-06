# Instalator MSI (kreator i cicha instalacja)

`HuherkoFakeSMTP-<wersja>-x64.msi` instaluje Huherko FakeSMTP jako usługę Windows `HuherkoFakeSMTP`. Można go
uruchomić z kreatorem (krok po kroku) albo bez okien (`/qn`) z narzędzi MDM i dystrybucji oprogramowania:
Microsoft Intune, zasady grupy (GPO), Configuration Manager (SCCM/MECM) i podobnych.

MSI kopiuje program do `C:\Program Files\HuherkoFakeSMTP` i wywołuje te same skrypty co paczka zip
(`deploy\install-service.ps1`, `deploy\uninstall-service.ps1`, opis w [wdrozenie-windows.md](wdrozenie-windows.md)).
Dzięki temu usługa, konto wirtualne `NT SERVICE\HuherkoFakeSMTP`, uprawnienia katalogów, ustawienia, pierwszy
administrator i reguły zapory wyglądają tak samo, niezależnie od sposobu instalacji.

Plik MSI i jego suma `.sha256` są dołączane do każdego wydania (`fork-v*`) obok paczki zip. Sprawdzenie sumy:

```powershell
(Get-FileHash .\HuherkoFakeSMTP-1.0.0-x64.msi -Algorithm SHA256).Hash.ToLower()
Get-Content .\HuherkoFakeSMTP-1.0.0-x64.msi.sha256
```

## Wymagane komponenty (instalator ich nie instaluje)

Instalator **niczego nie doinstalowuje**. Sprawdza komponenty na początku i:

- w kreatorze pokazuje stronę „Wymagane komponenty” z listą `[OK]` / `[BRAK]`, linkami do pobrania i przyciskiem
  **Sprawdź ponownie**. Przycisk **Dalej** jest zablokowany, dopóki czegoś brakuje;
- w trybie cichym kończy się kodem `1603` przed jakąkolwiek zmianą w systemie i zapisuje przyczynę (`FAKESMTP-250xx`)
  w logu MSI i w dzienniku zdarzeń Application (źródło `MsiInstaller`).

| Komponent | Wymaganie | Gdzie pobrać | Błąd |
|---|---|---|---|
| Windows | Windows 10 1809 / Windows Server 2019 lub nowszy, 64-bitowy | | `FAKESMTP-25003` |
| Uprawnienia | instalacja jako administrator (kreator poprosi o zgodę UAC) | | `FAKESMTP-25004` |
| .NET | **ASP.NET Core Runtime 11 (x64)** razem z **.NET Runtime 11 (x64)**; najprościej „ASP.NET Core Runtime 11 – Windows Hosting Bundle”. Wersje preview nie wystarczą. | <https://dotnet.microsoft.com/download/dotnet/11.0> | `FAKESMTP-25001` |
| PowerShell | PowerShell 7.4 lub nowszy (`pwsh.exe`; skrypty instalacji nie działają w Windows PowerShell 5.1) | <https://aka.ms/powershell-release?tag=lts> (plik MSI x64) | `FAKESMTP-25002` |
| Porty | przy pierwszej instalacji: wolne porty SMTP (25), włączonych IMAP/POP3 (143/110) i panelu WWW (5000) | | `FAKESMTP-25005` |
| Usługa | brak usługi `HuherkoFakeSMTP` z innego katalogu (np. z paczki zip rozpakowanej gdzie indziej) | | `FAKESMTP-25006` |

Program jest wersją zależną od frameworka (.NET 11), więc nie zawiera własnego środowiska .NET. Aktualizacje
zabezpieczeń .NET instaluje się osobno (Windows Update / Microsoft Update albo nowszy Hosting Bundle) bez
przebudowy instalatora.

W Intune dodaj .NET i PowerShell jako osobne aplikacje i ustaw je jako **zależności** (Dependencies) aplikacji
Huherko FakeSMTP, żeby zainstalowały się wcześniej.

## Kreator

1. **Powitanie**.
2. **Wymagane komponenty**: lista i linki; Dalej dopiero, gdy wszystko jest.
3. **Licencja**: licencja BSD 3-Clause projektu smtp4dev, na którym oparty jest Huherko FakeSMTP.
4. **Katalog instalacji** (domyślnie `C:\Program Files\HuherkoFakeSMTP`).
5. **Protokoły i porty**: port SMTP; IMAP i POP3 są **wyłączone**, włącza się je świadomie polem wyboru (wtedy
   aktywne jest pole portu). Uwaga o haśle przesyłanym bez TLS.
6. **Sieć i zapora**: adres nasłuchu (puste = wszystkie interfejsy), adres panelu WWW (puste =
   `http://127.0.0.1:5000`, tylko ten komputer), skąd wolno się łączyć (domyślnie `LocalSubnet`).
7. **Administrator**: login i hasło (pola maskowane, potwierdzenie). Hasło jest sprawdzane tymi samymi regułami co
   w programie: co najmniej 12 znaków, bez loginu w haśle, bez prostych sekwencji i haseł trywialnych. Można
   odznaczyć „Utwórz administratora teraz” i założyć go później na `/setup` z tego komputera.
8. **Podsumowanie** wszystkich ustawień, potem **Gotowy do instalacji**, **postęp** (kroki skryptu instalacji)
   i **koniec** z adresem panelu.

Każde Dalej na stronach ustawień sprawdza wpisane wartości (te same reguły co przy cichej instalacji) i pokazuje
listę problemów do poprawienia.

Przy **aktualizacji** (uruchomienie nowszej wersji MSI) kreator pokazuje tylko wymagania i „Gotowy do aktualizacji”:
ustawienia, konta i wiadomości zostają.

## Cicha instalacja

```cmd
msiexec /i HuherkoFakeSMTP-1.0.0-x64.msi /qn /norestart /l*v "%TEMP%\HuherkoFakeSMTP-install.log" ^
  ADMIN_USER=admin ADMIN_PASSWORD="<hasło>" SMTP_PORT=25 FIREWALL_REMOTE_ADDRESSES=10.0.0.0/8
```

Zasada: **pusta (niepodana) właściwość = bez zmian**. Przy pierwszej instalacji oznacza to wartość domyślną, przy
aktualizacji i naprawie wartość z poprzedniej instalacji albo ustawioną w panelu. Wszystkie wartości są sprawdzane
przed jakąkolwiek zmianą w systemie; błędna wartość kończy instalację kodem `1603` z błędem `FAKESMTP-25010`.

### Właściwości

| Właściwość | Wartości | Domyślnie (pierwsza instalacja) | Opis |
|---|---|---|---|
| `INSTALLDIR` | pełna ścieżka | `C:\Program Files\HuherkoFakeSMTP\` | katalog programu; przy aktualizacji brany z rejestru |
| `DATADIR` | pełna ścieżka | `C:\ProgramData\HuherkoFakeSMTP` | baza, ustawienia, klucze; nie może leżeć w `INSTALLDIR` |
| `SERVICE_ACCOUNT` | `Virtual`, `LocalService`, `NetworkService`, `NT SERVICE\…`, gMSA `DOMENA\konto$` | `Virtual` (`NT SERVICE\HuherkoFakeSMTP`) | konto usługi; `LocalSystem` i konta z hasłem są odrzucane (konto z hasłem: skrypt `install-service.ps1 -ServiceCredential`) |
| `SMTP_PORT` | 1–65535 | 25 | port SMTP |
| `ENABLE_IMAP` | `1` / `0` | wyłączony | włącza / wyłącza IMAP |
| `IMAP_PORT` | 1–65535 | 143 | port IMAP; podany bez `ENABLE_IMAP` też włącza IMAP; ignorowany przy `ENABLE_IMAP=0` |
| `ENABLE_POP3` | `1` / `0` | wyłączony | włącza / wyłącza POP3 |
| `POP3_PORT` | 1–65535 | 110 | port POP3 (jak `IMAP_PORT`) |
| `LISTEN_ADDRESS` | adres IP | wszystkie interfejsy | adres nasłuchu SMTP/IMAP/POP3 (`ServerOptions:BindAddress`) |
| `WEB_URLS` | `http(s)://host:port`, kilka rozdzielonych `;` | `http://127.0.0.1:5000` | adres panelu WWW; zdalny HTTP przesyła hasła otwartym tekstem |
| `FIREWALL_REMOTE_ADDRESSES` | `LocalSubnet`, `Intranet`, IP, CIDR, zakres `a-b`; lista po przecinku | `LocalSubnet` | skąd wolno się łączyć; `Any`, `Internet`, `0.0.0.0/0` są odrzucane |
| `FIREWALL_PROFILES` | `Domain`, `Private`, `Public` po przecinku | `Domain,Private` | profile reguł zapory |
| `SKIP_FIREWALL` | `1` | zapora zarządzana | nie twórz reguł zapory (np. zapora zarządzana centralnie przez GPO) |
| `ADMIN_USER` | login (litery, cyfry, `. _ - @`, do 64 znaków) | brak | pierwszy administrator; wymaga `ADMIN_PASSWORD`; pomijany, gdy administrator już istnieje |
| `ADMIN_PASSWORD` | hasło zgodne z polityką | brak | **właściwość ukryta**: w logu MSI zastępowana gwiazdkami, do programu trafia tylko przez standardowe wejście, nie jest zapisywana na dysku |
| `START_SERVICE` | `1` / `0` | `1` | `0` = nie uruchamiaj usługi po instalacji |
| `SKIP_PORT_CHECK` | `1` | sprawdzanie | pomija sprawdzanie wolnych portów |
| `PWSH_PATH` | ścieżka `pwsh.exe` | wyszukiwany | PowerShell 7 w niestandardowym miejscu |
| `REMOVE_DATA` | `1` | dane zostają | **tylko przy odinstalowaniu**: usuwa też katalog danych (nieodwracalnie) |

Bez `ADMIN_USER` instalacja tworzy usługę bez administratora; utworzysz go na stronie `/setup` otwartej z tego
komputera (albo zdalnie z jednorazowym tokenem z pliku w katalogu danych). Po instalacji możesz też użyć
`Huherko.FakeSmtp.exe --bootstrap-admin --admin-user <login>` (hasło ze standardowego wejścia).

### Hasło administratora przy cichej instalacji

Decyzja właściciela: hasło **wpisuje administrator** (w kreatorze w polu maskowanym, przy cichej instalacji we
właściwości `ADMIN_PASSWORD`). Instalator nie generuje haseł. Co chroni hasło:

- `ADMIN_PASSWORD` jest właściwością ukrytą (`MsiHiddenProperties`): w logu MSI widać `**********`, akcje, które je
  przenoszą, mają ukryte dane (`HideTarget`);
- do `install-service.ps1` i do programu hasło trafia wyłącznie przez standardowe wejście, nigdy w argumentach
  procesu, zmiennych środowiskowych ani plikach;
- test CI szuka hasła w logach MSI i we wszystkich plikach w katalogu programu i danych.

Czego instalator nie kontroluje: wiersz poleceń zapisany w narzędziu dystrybucji. Intune przechowuje komendę
instalacji aplikacji Win32 w konfiguracji aplikacji (widoczną dla jej administratorów), a agent Intune Management
Extension może ją zapisać w swoim logu na urządzeniu. Dlatego:

1. ustaw hasło tymczasowe tylko do pierwszego logowania,
2. zaraz po instalacji zaloguj się i zmień hasło w panelu (albo w panelu zaznacz „wymagaj zmiany hasła”),
3. po wdrożeniu usuń hasło z komendy aplikacji w Intune (aktualizacje nie potrzebują `ADMIN_*`, bo administrator już
   istnieje).

## Kody wyjścia i błędy

`msiexec` zwraca standardowe kody Windows Installer. Przyczynę błędu `1603` instalator zapisuje jako
`FAKESMTP-<numer>: opis` w logu MSI (`/l*v`) i w dzienniku zdarzeń Application (źródło `MsiInstaller`, zdarzenia
10005 / 11708). W kreatorze ten sam tekst pokazuje okno błędu.

| Kod msiexec | Znaczenie |
|---|---|
| `0` | sukces |
| `3010` | sukces, wymagany restart (zwykle nie występuje) |
| `1602` | anulowano w kreatorze |
| `1603` | błąd instalacji: szczegóły w `FAKESMTP-250xx` poniżej |
| `1618` | trwa inna instalacja MSI (Intune ponowi) |
| `1638` | zainstalowana jest już inna wersja tego produktu (np. nowsza: najpierw odinstaluj) |
| `1625`, `1633` | instalacja zablokowana zasadami / niewłaściwa platforma (wymagany Windows x64) |

| Błąd | Znaczenie | Co zrobić |
|---|---|---|
| `FAKESMTP-25001` | brak .NET Runtime 11 lub ASP.NET Core Runtime 11 (x64) | zainstaluj ASP.NET Core Runtime 11 (Hosting Bundle) |
| `FAKESMTP-25002` | brak PowerShell 7.4+ | zainstaluj PowerShell 7 LTS (MSI x64) albo podaj `PWSH_PATH` |
| `FAKESMTP-25003` | Windows starszy niż 10 1809 / Server 2019 albo 32-bitowy | |
| `FAKESMTP-25004` | instalacja bez uprawnień administratora | uruchom jako administrator / w kontekście System (Intune) |
| `FAKESMTP-25005` | port zajęty przez inny program | zwolnij port albo podaj inny (`SMTP_PORT=2525`), ewentualnie `SKIP_PORT_CHECK=1` |
| `FAKESMTP-25006` | istnieje usługa `HuherkoFakeSMTP` z innego katalogu | odinstaluj ją `deploy\uninstall-service.ps1` (bez `-RemoveData`, dane zostaną) albo instaluj do tego samego `INSTALLDIR` |
| `FAKESMTP-25010` | błędna wartość właściwości (nazwa i powód w opisie) | popraw komendę |
| `FAKESMTP-25011` | login lub hasło administratora niezgodne z polityką | popraw `ADMIN_USER` / `ADMIN_PASSWORD` |
| `FAKESMTP-25012` | `ADMIN_USER` bez `ADMIN_PASSWORD` | podaj hasło albo usuń `ADMIN_USER` |
| `FAKESMTP-25020` | `install-service.ps1` odrzucił parametry (kod 10) | opis w logu (wiersz `BŁĄD (10)`) |
| `FAKESMTP-25021` | nie utworzono administratora (kod 11) | opis w logu |
| `FAKESMTP-25022` | weryfikacja po instalacji wykryła błąd (kod 12) | sekcja `verify-installation` w logu, dziennik zdarzeń `HuherkoFakeSMTP` |
| `FAKESMTP-25023` | inny błąd skryptu instalacji | ostatnie linie błędu w logu |
| `FAKESMTP-25024` | skrypt nie skończył się w 15 minut | |
| `FAKESMTP-25030` | odinstalowanie nie usunęło wszystkiego (tylko wpis w logu; odinstalowanie się nie przerywa) | sprawdź usługę i grupę zapory `HuherkoFakeSMTP` |

Nieudana **pierwsza** instalacja jest wycofywana: usługa, reguły zapory i źródło dziennika zdarzeń są usuwane,
katalog danych zostaje. Nieudana aktualizacja zostawia działającą poprzednią konfigurację usługi tam, gdzie się da;
uruchom instalację ponownie po usunięciu przyczyny.

## Aktualizacja i odinstalowanie

- **Aktualizacja** (major upgrade): uruchom nowszą wersję MSI, bez właściwości. Stara wersja jest usuwana, nowa
  instalowana; katalog danych, konta, wiadomości, ustawienia (także zmienione w panelu), konto usługi, katalog danych
  i zakres zapory zostają. Właściwości podane przy aktualizacji zmieniają odpowiednie ustawienia (np.
  `ENABLE_POP3=1`). Starszej wersji nie da się zainstalować na nowszą.
- **Odinstalowanie**: usuwa usługę, reguły zapory z grupy `HuherkoFakeSMTP`, źródło dziennika zdarzeń i katalog
  programu. **Dane zostają** (ponowna instalacja ich użyje). Usunięcie danych: `REMOVE_DATA=1`.
- **Przejście z paczki zip**: zainstaluj MSI do tego samego katalogu (`C:\Program Files\HuherkoFakeSMTP`); MSI
  przejmie usługę i dane. Usługa z innego katalogu to błąd `FAKESMTP-25006`.

```cmd
:: odinstalowanie, dane zostają
msiexec /x HuherkoFakeSMTP-1.0.0-x64.msi /qn /norestart
:: odinstalowanie razem z danymi (nieodwracalne)
msiexec /x HuherkoFakeSMTP-1.0.0-x64.msi /qn /norestart REMOVE_DATA=1
:: bez pliku MSI: kod produktu z "Programy i funkcje" albo z rejestru
msiexec /x {KOD-PRODUKTU} /qn /norestart
```

## Microsoft Intune

### Aplikacja Win32 (zalecane)

Spakuj MSI narzędziem Microsoft Win32 Content Prep Tool (`IntuneWinAppUtil.exe -c <katalog> -s HuherkoFakeSMTP-1.0.0-x64.msi -o <wyjście>`)
i dodaj aplikację typu **Windows app (Win32)**:

| Pole | Wartość |
|---|---|
| Install command | `msiexec /i "HuherkoFakeSMTP-1.0.0-x64.msi" /qn /norestart /l*v "%ProgramData%\Microsoft\IntuneManagementExtension\Logs\HuherkoFakeSMTP-install.log" ADMIN_USER=admin ADMIN_PASSWORD="<hasło tymczasowe>" FIREWALL_REMOTE_ADDRESSES=10.0.0.0/8` |
| Uninstall command | `msiexec /x {KOD-PRODUKTU} /qn /norestart` (Intune uzupełnia kod produktu automatycznie dla MSI) |
| Install behavior | **System** |
| Device restart behavior | Determine behavior based on return codes |
| Return codes | domyślne: `0` sukces, `1707` sukces, `3010` miękki restart, `1641` twardy restart, `1618` ponów |
| Requirements | Windows 10 1809+, architektura x64 |
| Dependencies | ASP.NET Core Runtime 11 (Hosting Bundle) i PowerShell 7 jako osobne aplikacje Win32, „Automatically install” |
| Detection rule | **MSI** – kod produktu (Intune wypełnia go z pliku); przy kolejnych wersjach z regułą „MSI product version check: Greater than or equal to” |

Alternatywna reguła wykrywania (niezależna od kodu produktu, który zmienia się z każdą wersją): **Registry**,
`HKEY_LOCAL_MACHINE\SOFTWARE\HuherkoFakeSMTP`, wartość `Version`, porównanie wersji „Greater than or equal to”
`1.0.0` (64-bitowy widok rejestru: „Associated with a 32-bit app on 64-bit clients” = **No**).

Aktualizacja w Intune: nowa aplikacja z nowszą wersją MSI i relacją **Supersedence** do poprzedniej (bez
„Uninstall previous version”: major upgrade MSI sam zastępuje starą wersję i zachowuje dane). W komendzie
aktualizacji nie podawaj `ADMIN_*`.

### Aplikacja Line-of-business (LOB)

Typ **Windows app (Line-of-business app)**, plik `.msi`, „App install context: Device”, „Command-line arguments”:
`/qn ADMIN_USER=admin ADMIN_PASSWORD="<hasło tymczasowe>" FIREWALL_REMOTE_ADDRESSES=10.0.0.0/8`. Intune sam
wykrywa produkt po kodzie MSI. Aplikacje LOB nie obsługują zależności, więc .NET 11 i PowerShell 7 muszą być
zainstalowane wcześniej (inaczej instalacja skończy się `1603` z `FAKESMTP-25001`/`25002`). Do zależności i
logów zalecana jest aplikacja Win32.

## Zasady grupy (GPO)

Przypisanie oprogramowania przez GPO (Konfiguracja komputera → Zasady → Ustawienia oprogramowania → Instalacja
oprogramowania) nie przyjmuje właściwości z wiersza poleceń. Użyj transformacji MST z ustawionymi właściwościami
(np. Orca: tabela `Property`, dodaj `SMTP_PORT`, `FIREWALL_REMOTE_ADDRESSES`, …) albo skryptu startowego komputera:

```cmd
msiexec /i "\\serwer\udzial\HuherkoFakeSMTP-1.0.0-x64.msi" /qn /norestart /l*v "%WINDIR%\Temp\HuherkoFakeSMTP.log" FIREWALL_REMOTE_ADDRESSES=Intranet
```

Nie umieszczaj hasła administratora w MST ani w skrypcie na udziale sieciowym; zainstaluj bez `ADMIN_USER` i
utwórz administratora na `/setup` z serwera albo przez `--bootstrap-admin`.

## Configuration Manager (SCCM / MECM)

Aplikacja z typem wdrożenia **Windows Installer (*.msi file)**:

- Installation program: `msiexec /i "HuherkoFakeSMTP-1.0.0-x64.msi" /qn /norestart /l*v "%WINDIR%\CCM\Logs\HuherkoFakeSMTP-install.log" ADMIN_USER=admin ADMIN_PASSWORD="<hasło tymczasowe>"`
- Uninstall program: `msiexec /x {KOD-PRODUKTU} /qn /norestart`
- Detection method: kod produktu MSI (uzupełniany automatycznie) albo rejestr `HKLM\SOFTWARE\HuherkoFakeSMTP\Version`
- Installation behavior: Install for system; Logon requirement: Whether or not a user is logged on
- Dependencies: ASP.NET Core Runtime 11 i PowerShell 7 jako osobne aplikacje.

## Rozwiązywanie problemów

- **Log instalacji**: zawsze dodawaj `/l*v <plik>`. Szukaj `FAKESMTP-` (przyczyna), `Wymagania:` (wynik sprawdzenia
  komponentów), `Konfiguracja:` (właściwości po walidacji, bez hasła) i wierszy skryptu instalacji (wcięte, z `==>`).
- **Dziennik zdarzeń**: Application, źródła `MsiInstaller` (wynik instalacji) i `HuherkoFakeSMTP` (start usługi).
- **Usługa nie startuje po instalacji**: `deploy\verify-installation.ps1` w katalogu programu pokazuje usługę, porty,
  zaporę i ACL; najczęściej port zajęty po instalacji albo brak .NET po jego odinstalowaniu.
- **Wiele instalacji naraz** (`1618`): Intune i SCCM ponawiają automatycznie.
- **Zapora**: po dodaniu listenera w panelu uruchom `deploy\update-firewall-rules.ps1`; MSI ustawia reguły tylko przy
  instalacji i aktualizacji.
- **Zmiana ustawień bez reinstalacji**: panel administratora albo ponowne uruchomienie skryptu
  `deploy\install-service.ps1` z parametrami.

## Podpisywanie kodu (opcjonalne)

MSI nie jest podpisany. Windows SmartScreen i zasady AppLocker / WDAC mogą wymagać podpisu. Aby go dodać:

1. Zdobądź certyfikat podpisywania kodu (Authenticode; np. organizacyjny z wewnętrznego CA dla wdrożeń
   wewnętrznych albo publiczny OV/EV) albo użyj usługi **Azure Trusted Signing** / klucza w HSM (Azure Key Vault).
2. Podpisz najpierw pliki programu (`Huherko.FakeSmtp.exe`, akcje `HuherkoFakeSmtp.MsiActions.CA.dll`), potem MSI,
   zawsze z serwerem znacznika czasu:

   ```powershell
   signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /f cert.pfx /p $env:CERT_PASSWORD out\app\Huherko.FakeSmtp.exe
   # ... build-msi.ps1 ...
   signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /d "Huherko FakeSMTP" /f cert.pfx /p $env:CERT_PASSWORD out\msi\HuherkoFakeSMTP-1.0.0-x64.msi
   signtool verify /pa /v out\msi\HuherkoFakeSMTP-1.0.0-x64.msi
   ```

3. W CI (`.github/workflows/fork-windows-package.yml`, zadanie `msi`) dodaj krok po „Budowa MSI”: certyfikat jako
   sekret repozytorium (PFX w Base64 + hasło) albo logowanie OIDC do Azure (Trusted Signing / Key Vault z
   `AzureSignTool`). Sumę `.sha256` licz **po** podpisaniu. Nigdy nie zapisuj certyfikatu ani hasła w repozytorium.

## Budowa instalatora (dla opiekunów)

Instalator buduje CI na Windows (`fork-windows-package.yml`: zadania `msi` i `msi-test`). Lokalnie na Windows:

```powershell
dotnet publish Huherko.FakeSmtp/Huherko.FakeSmtp.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o out/app
dotnet tool install --global wix --version 7.0.1
wix eula accept wix7
wix extension add -g WixToolset.UI.wixext/7.0.1
./deploy/windows/msi/build-msi.ps1 -AppPath out/app -Version 1.0.0 -OutputPath out/msi
```

Źródła: `deploy/windows/msi/` (`Package.wxs`, `Ui.wxs`, akcje niestandardowe `CustomActions/` z testami
`CustomActions.Tests/`, test na Windows `tests/Invoke-MsiSmokeTest.ps1`). Narzędzie: WiX Toolset 7.0.1 (ADR-046).

### Licencja WiX 7 (OSMF EULA)

Binaria WiX 7 (narzędzie `wix`, rozszerzenie `WixToolset.UI.wixext`, pakiety `WixToolset.Dtf.*`) są objęte umową
[Open Source Maintenance Fee](https://wixtoolset.org/osmf/). Bez jej akceptacji `wix` i kompilacja akcji
niestandardowych kończą się błędem `WIX7015`. Opłata dotyczy tylko podmiotów, które zarabiają na projekcie
korzystającym z WiX. Huherko FakeSMTP jest darmowy i niekomercyjny: właściciel nie prowadzi działalności
gospodarczej, nie zarabia na projekcie, a każdy może go pobrać bezpłatnie. Dlatego umowę akceptujemy jawnie:

- CI: krok `wix eula accept wix7` w zadaniu `msi` (`fork-windows-package.yml`),
- akcje niestandardowe: właściwość `<AcceptEula>wix7</AcceptEula>` w `CustomActions/HuherkoFakeSmtp.MsiActions.csproj`,
- lokalnie: każdy budujący sam uruchamia `wix eula accept wix7` (patrz polecenia wyżej).

**Jeśli projekt stanie się komercyjny** (sprzedaż, płatne wsparcie, przychód firmy z jego użycia), trzeba albo
wykupić OSMF u opiekunów WiX, albo wrócić do WiX 5.0.2 (licencja MS-RL, bez OSMF): `wix` i
`WixToolset.UI.wixext` w wersji 5.0.2, `WixToolset.Dtf.*` 5.0.2, bez `AcceptEula` i kroku `wix eula accept`.
Składnia `Package.wxs`/`Ui.wxs` jest ta sama w obu wersjach.
