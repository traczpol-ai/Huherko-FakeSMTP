# Huherko FakeSMTP jako usługa Windows

Licencja i pochodzenie: program powstał na bazie smtp4dev (licencja BSD 3-Clause, pełny tekst w `LICENSE.md` w paczce).

Etap 12, decyzja architektoniczna ADR-032 (`docs/customization/ARCHITECTURE-DECISIONS.md`).

## Paczka

CI (`.github/workflows/fork-windows-package.yml`) buduje `huherko-fakesmtp-win-x64-<wersja>.zip` (+ `.sha256`):

```
huherko-fakesmtp-win-x64-<wersja>\
  app\                       program win-x64 zależny od frameworka (wymaga ASP.NET Core Runtime 11)
  install-service.ps1        instalacja i aktualizacja
  update-firewall-rules.ps1  synchronizacja reguł zapory z listenerami
  verify-installation.ps1    kontrola instalacji (PASS/WARN/FAIL)
  uninstall-service.ps1      deinstalacja
  FakeSmtpDeployment.psm1    wspólne funkcje
  LICENSE.md                 licencja BSD 3-Clause (nota copyright projektu bazowego), wymagana przy redystrybucji
```

Ten sam program jest też w instalatorze MSI (`HuherkoFakeSMTP-<wersja>-x64.msi`, kreator i cicha instalacja dla Intune/GPO/SCCM),
który wywołuje te skrypty: [`docs/pl/instalator-msi.md`](../../docs/pl/instalator-msi.md).

Wymagania: Windows Server 2016+ / Windows 10+, **ASP.NET Core Runtime 11 (x64)** (Hosting Bundle z
https://dotnet.microsoft.com/download/dotnet/11.0; brak = kod wyjścia 10) i **PowerShell 7+ (`pwsh`)**, konsola uruchomiona jako administrator.
Windows PowerShell 5.1 (`powershell.exe`) nie jest obsługiwany (decyzja właściciela); skrypty mają
`#Requires -Version 7.0` i w 5.1 zatrzymają się z komunikatem. Instalacja pwsh: `winget install --id Microsoft.PowerShell`
albo MSI z https://aka.ms/powershell-release?tag=lts. Przed rozpakowaniem sprawdź sumę: `Get-FileHash .\huherko-fakesmtp-win-x64-*.zip -Algorithm SHA256`.
Pliki z internetu odblokuj: `Get-ChildItem -Recurse | Unblock-File`.

## Instalacja

W `pwsh` uruchomionym jako administrator:

```powershell
.\install-service.ps1 -AdminUser admin
```

Skrypt zapyta o `Administrator Password` i `Confirm Password` (bez echa). Hasło trafia do `Huherko.FakeSmtp.exe
--bootstrap-admin` wyłącznie przez stdin procesu: nie ma go w argumentach, zmiennych środowiskowych, plikach,
logach ani historii poleceń. Polityka haseł jak w panelu (min. długość, nie może zawierać loginu).

Co robi instalator:

| Krok | Szczegóły |
|---|---|
| Program | kopiuje `app\` do `-InstallDir` (domyślnie `C:\Program Files\HuherkoFakeSMTP`), ACL: SYSTEM i Administrators pełna kontrola, Users odczyt; skrypty trafiają do `<InstallDir>\deploy` |
| Usługa | nazwa `HuherkoFakeSMTP`, start automatyczny, restart po awarii (1 min, 1 min, 5 min), wiersz poleceń `"<exe>" --service "--baseappdatapath=<DataDir>"` |
| Konto usługi | domyślnie wirtualne `NT SERVICE\HuherkoFakeSMTP` (bez hasła, bez uprawnień administratora). Inne: `-ServiceAccount LocalService`, `NetworkService`, gMSA `DOMENA\konto$`, albo `DOMENA\konto -ServiceCredential (Get-Credential)` (konto musi mieć prawo „Log on as a service”). LocalSystem jest odrzucane |
| Dane | `-DataDir` (domyślnie `C:\ProgramData\HuherkoFakeSMTP`): baza SQLite (konta z hashami haseł, reguły, listenery, wiadomości), `appsettings.json` użytkownika, token bootstrapu. ACL bez dziedziczenia: SYSTEM, Administrators, konto usługi (Modify) |
| Ustawienia | tylko jawnie podane: `-WebUrls`, `-SmtpPort`, `-BindAddress`; zapis do `<DataDir>\appsettings.json` (tego samego pliku, który zmienia panel Settings) |
| IMAP i POP3 | **domyślnie wyłączone** (pierwsza instalacja zapisuje `ImapPort`/`Pop3Port` = `null`). Włączenie świadomie: `-EnableImap` (143), `-EnablePop3` (110) albo `-ImapPort`/`-Pop3Port <port>`; wyłączenie: `-DisableImap`/`-DisablePop3`. Ponowna instalacja bez tych parametrów nie zmienia ich stanu (np. włączonego w panelu) |
| Certyfikat TLS | `-TlsCertificatePath <plik.pfx>` importuje certyfikat do `LocalMachine\My` (klucz nieeksportowalny, odczyt dla konta usługi) i włącza STARTTLS dla SMTP i STLS dla POP3; hasło PFX tylko interaktywnie, przez `-TlsCertificatePassword` (SecureString) albo `-TlsCertificatePasswordFromStdin`, nigdzie nie zapisywane; `-TlsMode None/StartTls/ImplicitTls`. Ponowna instalacja bez tych parametrów zostawia certyfikat. Szczegóły: [instalator MSI](../../docs/pl/instalator-msi.md#certyfikat-tls-z-pliku-pfx) |
| Administrator | tylko gdy bootstrap jest otwarty (brak administratora). Ponowna instalacja nie zmienia kont |
| Zapora | grupa `HuherkoFakeSMTP`: jedna reguła na port, tylko TCP, tylko program Huherko FakeSMTP, tylko `-FirewallRemoteAddress` (domyślnie `LocalSubnet`) i profile `-FirewallProfile` (domyślnie Domain, Private). Any, Internet, `0.0.0.0/0` są odrzucane. Listenery na loopbacku nie dostają reguły |
| Kontrola | start usługi i `verify-installation.ps1` |

Instalacja nienadzorowana (np. z sejfu sekretów), bez hasła w wierszu poleceń:

```powershell
$cred = Get-Credential admin          # albo PSCredential z SecretManagement
.\install-service.ps1 -AdminCredential $cred -SmtpPort 25 -FirewallRemoteAddress 10.20.0.0/16,10.30.5.10   # tylko SMTP
.\install-service.ps1 -EnableImap -FirewallRemoteAddress 10.20.0.0/16,10.30.5.10                       # później: włączenie IMAP
```

Z narzędzi automatyzacji (tak robi instalator MSI) hasło można podać jednym wierszem na standardowym wejściu:
`-AdminUser admin -AdminPasswordFromStdin`.

Kody wyjścia `install-service.ps1`: `0` sukces, `10` błędne parametry albo brak ASP.NET Core Runtime 11 (przed
jakąkolwiek zmianą), `11` nie utworzono administratora, `12` weryfikacja po instalacji wykryła błąd, inne = nieoczekiwany
błąd. Przyczyna jest w wierszu `BŁĄD (<kod>): ...` na stderr.

Aktualizacja: uruchom `install-service.ps1` z nowej paczki. Parametry niepodane (`-DataDir`, `-ServiceAccount`,
`-FirewallRemoteAddress`, `-FirewallProfile`, `-SkipFirewall`) są brane z poprzedniej instalacji (`deployment.json`),
więc ponowne uruchomienie nie przenosi danych ani nie resetuje zapory. Usługa jest zatrzymywana,
program podmieniany, dane i konta zostają. Bez `-AdminUser` przy zamkniętym bootstrapie nic nie jest pytane.

Panel WWW domyślnie słucha tylko na `http://127.0.0.1:5000` (etap 10b). Panel zdalnie: `-WebUrls "https://*:5443"`
z certyfikatem Kestrel albo reverse proxy z TLS; dla zdalnego `http://` instalator ostrzega, że hasła idą otwartym
tekstem.

## Po dodaniu listenera w panelu

Usługa działa bez uprawnień administratora i nie zmienia zapory sama. Po dodaniu, zmianie albo usunięciu listenera
(zakładka Listeners) albo zmianie portów w Settings:

```powershell
& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\update-firewall-rules.ps1"          # -WhatIf pokazuje zmiany
& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\update-firewall-rules.ps1" -FirewallRemoteAddress 10.20.0.0/16
```

Skrypt czyta efektywne listenery przez `Huherko.FakeSmtp.exe --deployment-info` (JSON bez haseł, tokenów i wiadomości)
i doprowadza grupę reguł do zgodności. `verify-installation.ps1` zgłasza brakujące reguły jako FAIL.

## Weryfikacja

```powershell
& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\verify-installation.ps1"
```

Sprawdza: usługę (działa, start automatyczny, konto, wiersz poleceń bez sekretów), ACL katalogu programu i danych,
zamknięty bootstrap i brak pliku tokenu, wyłączony relay, nasłuch każdego włączonego listenera przez proces usługi,
powitanie SMTP 220, reguły zapory (komplet, bez Any), panel WWW (odpowiada, `/api/messages` bez logowania = 401).
Kod wyjścia 1 przy dowolnym FAIL; `-PassThru` zwraca obiekty.

## Deinstalacja

```powershell
& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\uninstall-service.ps1"               # dane zostają
& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\uninstall-service.ps1" -RemoveData   # także baza i ustawienia (pyta o potwierdzenie)
```

## Rozwiązywanie problemów z usługą

- Konto wirtualne `NT SERVICE\HuherkoFakeSMTP` i gMSA są ustawiane przez `sc.exe config <usługa> obj= <konto>` bez hasła
  (SCM wymaga wtedy hasła NULL; `Win32_Service.Change` z pustym hasłem kończy się kodem 22). Ręcznie:
  `sc.exe config HuherkoFakeSMTP obj= "NT SERVICE\HuherkoFakeSMTP"`.
- Stan usługi: `sc.exe qc HuherkoFakeSMTP`, `sc.exe qsidtype HuherkoFakeSMTP`, dziennik Application (źródło `HuherkoFakeSMTP`,
  rejestrowane przez instalator) i dziennik System (Service Control Manager).
- Po starcie `verify-installation.ps1` czeka do 60 s (`-StartupTimeoutSeconds`), aż usługa otworzy porty.

## Odzyskanie dostępu

Bootstrap zamyka się na stałe po utworzeniu pierwszego administratora (ADR-018). Gdy administrator nie został
utworzony podczas instalacji (`-SkipBootstrap`), załóż go po starcie usługi lokalnie na `http://localhost:5000/setup`
albo tokenem z `<DataDir>\bootstrap-token.txt` (plik czyta tylko konto usługi, SYSTEM i Administrators).

## Testy skryptów

```powershell
./deploy/windows/tests/Invoke-ScriptAnalysis.ps1      # profil zgodności PowerShell 7 na Windows
Invoke-Pester deploy/windows/tests/FakeSmtpDeployment.Tests.ps1
$env:FAKESMTP_EXE = 'C:\...\Huherko.FakeSmtp.exe'; Invoke-Pester deploy/windows/tests/FakeSmtpDeployment.Integration.Tests.ps1
```

Pliki są w UTF-8 (bez BOM); PowerShell 7 czyta je tak domyślnie. Testy działają też w pwsh na Linuksie (bez części Windows: SCM, zapora, ACL).
