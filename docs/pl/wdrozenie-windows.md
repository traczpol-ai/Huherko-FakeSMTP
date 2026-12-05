# Wdrożenie Windows (PowerShell 7+)

Pełna instrukcja krok po kroku: [`deploy/windows/README.md`](../../deploy/windows/README.md). Decyzje: ADR-032.
Tu skrót i zasady.

## Wymagania

- Windows Server 2016+ / Windows 10+, x64.
- **PowerShell 7+ (`pwsh`)**, konsola jako administrator. Windows PowerShell 5.1 nie jest obsługiwany (decyzja
  właściciela); skrypty mają `#Requires -Version 7.0` i `#Requires -RunAsAdministrator`.
- **ASP.NET Core Runtime 11 (x64)** razem z .NET Runtime 11 (Hosting Bundle, https://dotnet.microsoft.com/download/dotnet/11.0).
  Program jest zależny od frameworka (ADR-046); `install-service.ps1` przerywa instalację kodem 10, jeśli runtime brakuje.
- Paczka `huherko-fakesmtp-win-x64-<wersja>.zip` z sumą `.sha256` albo instalator MSI: [instalator-msi.md](instalator-msi.md)
  (kreator, cicha instalacja, Intune/GPO/SCCM).

## Instalacja

```powershell
Get-FileHash .\huherko-fakesmtp-win-x64-*.zip -Algorithm SHA256     # porównaj z .sha256
Expand-Archive .\huherko-fakesmtp-win-x64-*.zip -DestinationPath .\HuherkoFakeSMTP; cd .\HuherkoFakeSMTP
Get-ChildItem -Recurse | Unblock-File
.\install-service.ps1 -AdminUser admin                            # pyta o hasło bez echa
```

Efekt:

| Element | Wartość |
|---|---|
| Program | `C:\Program Files\HuherkoFakeSMTP` (Users tylko odczyt), skrypty w `deploy\` |
| Usługa | `HuherkoFakeSMTP`, start automatyczny, restart po awarii |
| Konto usługi | wirtualne `NT SERVICE\HuherkoFakeSMTP` (LocalSystem odrzucane) |
| Dane | `C:\ProgramData\HuherkoFakeSMTP` (ACL: SYSTEM, Administrators, konto usługi) |
| Pierwszy administrator | przez stdin `--bootstrap-admin`, hasło nie trafia do plików, logów ani historii |
| Zapora | grupa `HuherkoFakeSMTP`, jedna reguła na port, tylko program Huherko FakeSMTP, domyślnie `LocalSubnet`, profile Domain/Private; Any odrzucane |
| Panel WWW | `http://127.0.0.1:5000` (bez reguły zapory) |
| IMAP i POP3 | **wyłączone** (decyzja właściciela); włączenie: `-EnableImap` / `-EnablePop3` albo `-ImapPort` / `-Pop3Port` |

Instalacja nienadzorowana: `-AdminCredential $cred` (np. z SecretManagement), porty: `-SmtpPort`, `-EnableImap`,
`-ImapPort`, `-DisableImap`, `-EnablePop3`, `-Pop3Port`, `-DisablePop3`, `-BindAddress`, `-WebUrls`, zapora: `-FirewallRemoteAddress`,
`-FirewallProfile`.

## Po instalacji

1. Zaloguj się na `http://127.0.0.1:5000` kontem administratora.
2. Utwórz użytkowników (Users) i nadaj reguły (Access rules), sprawdź „Preview”.
3. Jeśli klienci IMAP/POP3 łączą się z sieci: dodaj listener IMAP/POP3 z TLS (Listeners), wyłącz albo ogranicz
   domyślny bez TLS, potem `update-firewall-rules.ps1`.
4. `verify-installation.ps1` — wszystko powinno być PASS (WARN dla relay, jeśli włączony świadomie).

## Utrzymanie

| Zadanie | Polecenie |
|---|---|
| Zmiana listenerów/portów | `& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\update-firewall-rules.ps1"` (`-WhatIf` = podgląd) |
| Kontrola | `& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\verify-installation.ps1"` (kod 1 przy FAIL) |
| Aktualizacja | `install-service.ps1` z nowej paczki, te same parametry; dane i konta zostają |
| Deinstalacja | `uninstall-service.ps1` (dane zostają), `-RemoveData` z potwierdzeniem |
| Odzyskanie dostępu administratora | PowerShell jako administrator: `& "$env:ProgramFiles\HuherkoFakeSMTP\Huherko.FakeSmtp.exe" --reset-admin-password --admin-user admin --baseappdatapath=C:\ProgramData\HuherkoFakeSMTP` (katalog danych bez cudzysłowów i końcowego `\`), hasło dwa razy (bez echa) |
| Kopia zapasowa | zatrzymaj usługę, skopiuj `C:\ProgramData\HuherkoFakeSMTP` (baza + ustawienia) |

## Panel zdalnie

Domyślnie panel jest tylko lokalny. Zdalnie: `-WebUrls "https://*:5443"` z certyfikatem Kestrel albo reverse proxy
z TLS (IIS/ARR, nginx). Zdalny `http://` przesyła hasła i ciasteczko sesji otwartym tekstem; instalator ostrzega.

## Co zostało zweryfikowane

Skrypty przeszły PSScriptAnalyzer (profil PowerShell 7 na Windows, 0 uwag) i 85 testów Pester w pwsh na Linuksie,
w tym przebieg instalacji z prawdziwym programem (atrapy tylko dla SCM, ACL i zapory). **Nie zostało uruchomione na
prawdziwym Windows:** rejestracja usługi, ACL NTFS, reguły zapory, `verify-installation.ps1`, `uninstall-service.ps1`.
Zadanie `smoke` w workflow `fork-windows-package.yml` uruchomiło się raz na GitHubie i znalazło błąd rejestracji
usługi z kontem wirtualnym; poprawka jest w etapie 12b (ADR-036) i czeka na scalenie. Przed pierwszym wdrożeniem
przejdź listę [ręcznego testu na Windows](windows-test-reczny.md) (O6, ADR-043).
