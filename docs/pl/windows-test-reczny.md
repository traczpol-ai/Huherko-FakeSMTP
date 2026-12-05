# Ręczny test instalacji na Windows (O6)

Lista do jednorazowego przejścia na prawdziwym Windows przed pierwszym wdrożeniem produkcyjnym. Skrypty z
`deploy/windows` przeszły PSScriptAnalyzer i testy Pester, ale część zachowań (SCM, ACL NTFS, zapora, konto
wirtualne) da się sprawdzić tylko na Windows. Decyzje: ADR-032, ADR-043.

**Stan na 2026-12-05.** Zadanie `smoke` w `.github/workflows/fork-windows-package.yml` przechodzi na
prawdziwym Windows Server 2025 (instalacja usługi z kontem `NT SERVICE\HuherkoFakeSMTP`, IMAP włączany przez
`-EnableImap`, restart, zapora, deinstalacja). Ten test ręczny sprawdza to samo na Twojej maszynie oraz punkty,
których CI nie obejmuje (dostęp z sieci, panel WWW, uprawnienia użytkowników, restart maszyny).

**Skąd paczka.** Wydanie `fork-v1.0.0` na GitHubie (Releases): `huherko-fakesmtp-win-x64-1.0.0.zip` i
`huherko-fakesmtp-win-x64-1.0.0.zip.sha256`. Paczka zawiera `app\` (program), skrypty `*.ps1`,
`FakeSmtpDeployment.psm1`, `README.md` i `LICENSE.md`.

**IMAP i POP3 są domyślnie wyłączone** (decyzja właściciela 2026-12-05). Włączasz je przy instalacji albo
aktualizacji: `-EnableImap` (port 143), `-EnablePop3` (port 110) albo `-ImapPort` / `-Pop3Port`; wyłączasz
`-DisableImap` / `-DisablePop3`. Ponowne uruchomienie `install-service.ps1` bez tych parametrów nie zmienia stanu.

## Środowisko

- Czysta maszyna wirtualna: Windows Server 2019 lub nowszy albo Windows 10 1809+ / 11, x64.
- **ASP.NET Core Runtime 11 (x64)** razem z .NET Runtime 11 (najprościej „ASP.NET Core Runtime 11 – Windows Hosting Bundle”). Od wersji 1.0.0 paczka jest zależna od frameworka, nie self-contained.
- PowerShell 7+ (`winget install Microsoft.PowerShell`), konsola **jako administrator**.
- Paczka `huherko-fakesmtp-win-x64-<wersja>.zip` i `.sha256` z wydania `fork-v1.0.0` (Releases). Instalator MSI z tego samego wydania testujesz osobno według `instalator-msi.md`.
- Druga maszyna w tej samej podsieci (albo host VM) do testów z sieci; klient pocztowy lub `curl`/`openssl`.
- Zapisuj wynik każdego punktu (OK / błąd + zrzut ekranu lub wyjście konsoli). Wyniki dołącz do raportu
  bezpieczeństwa (sprawa O6).

## 1. Paczka

| # | Krok | Oczekiwany wynik |
|---|---|---|
| 1.1 | `Get-FileHash .\huherko-fakesmtp-win-x64-*.zip -Algorithm SHA256` | zgodny z `.sha256` |
| 1.2 | `Expand-Archive`, `Get-ChildItem -Recurse \| Unblock-File` | bez błędów |
| 1.3 | `Test-Path .\LICENSE.md`, `Get-ChildItem .\app\Huherko.FakeSmtp.exe` | `True`, plik istnieje |
| 1.4 | `.\app\Huherko.FakeSmtp.exe --help` | lista opcji; bez ASP.NET Core Runtime 11 komunikat o brakującym frameworku |

## 2. Instalacja

| # | Krok | Oczekiwany wynik |
|---|---|---|
| 2.1 | `.\install-service.ps1 -AdminUser admin` (hasło dwa razy) | `==>` kroki bez błędu, na końcu podsumowanie |
| 2.2 | `Get-Service HuherkoFakeSMTP \| Format-List *` | `Running`, `StartType Automatic` |
| 2.3 | `sc.exe qc HuherkoFakeSMTP` | `SERVICE_START_NAME : NT SERVICE\HuherkoFakeSMTP`, ścieżka w cudzysłowie |
| 2.4 | `sc.exe qfailure HuherkoFakeSMTP` | restart po awarii |
| 2.5 | `Get-Acl "$env:ProgramData\HuherkoFakeSMTP" \| Format-List` | tylko SYSTEM, Administrators, `NT SERVICE\HuherkoFakeSMTP`; bez Users/Everyone |
| 2.6 | `Get-Acl "$env:ProgramFiles\HuherkoFakeSMTP"` | Users tylko odczyt |
| 2.7 | `Get-NetFirewallRule -Group HuherkoFakeSMTP \| Get-NetFirewallAddressFilter` | jedna reguła (tylko SMTP), `LocalSubnet`, brak `Any` |
| 2.7a | `Get-NetTCPConnection -State Listen \| Where-Object LocalPort -in 25,143,110` | nasłuchuje tylko SMTP (25); 143 i 110 zamknięte |
| 2.8 | Dziennik zdarzeń Application, źródło HuherkoFakeSMTP | wpis o starcie, brak błędów |
| 2.9 | Historia PowerShell (`Get-History`, `(Get-PSReadLineOption).HistorySavePath`) | hasło administratora nigdzie nie występuje |

## 3. Kontrola instalacji

| # | Krok | Oczekiwany wynik |
|---|---|---|
| 3.1 | `& "$env:ProgramFiles\HuherkoFakeSMTP\deploy\verify-installation.ps1"` | wszystkie PASS (WARN tylko świadome), kod 0 |
| 3.2 | Zatrzymaj usługę, uruchom 3.1 jeszcze raz | FAIL dla usługi i portów, kod 1; potem `Start-Service HuherkoFakeSMTP` |

## 4. Funkcje po instalacji

| # | Krok | Oczekiwany wynik |
|---|---|---|
| 4.1 | `http://127.0.0.1:5000`, logowanie `admin` | panel działa; z drugiej maszyny port 5000 niedostępny |
| 4.2 | Utwórz użytkownika `user1`, reguła `RECIPIENT_EMAIL = user1@test.local` | Preview pokazuje 0 wiadomości |
| 4.3 | Z drugiej maszyny wyślij 2 maile SMTP (do `user1@test.local` i do `inny@test.local`, BCC do `ukryty@test.local`) | oba w panelu administratora |
| 4.4 | Zaloguj się jako `user1` | widzi 1 wiadomość, bez adresu BCC |
| 4.5 | `.\install-service.ps1 -EnableImap` (aktualizacja, bez innych parametrów) | IMAP nasłuchuje na 143, druga reguła zapory, POP3 nadal wyłączony, wiadomości zostają |
| 4.5a | Zakładka Diagnostics jako administrator | ostrzeżenie o IMAP bez TLS (O5) |
| 4.6 | IMAP z drugiej maszyny kontem `user1` | widzi tylko swoją wiadomość |
| 4.7 | Dodaj listener IMAP z TLS (Listeners), potem `update-firewall-rules.ps1 -WhatIf` i bez `-WhatIf` | nowa reguła zapory dla portu TLS |
| 4.8 | Token API: menu → API tokens → Create, potem `curl -H "Authorization: Bearer <token>" http://127.0.0.1:5000/api/messages` | 200; po Revoke 401 |
| 4.9 | Wyloguj się, użyj starego cookie (narzędzia deweloperskie) | 401 (O8) |

## 5. Utrzymanie

| # | Krok | Oczekiwany wynik |
|---|---|---|
| 5.1 | Odzyskanie dostępu: `Huherko.FakeSmtp.exe --reset-admin-password --admin-user admin --baseappdatapath=C:\ProgramData\HuherkoFakeSMTP` przy zatrzymanej usłudze | kod 0, logowanie nowym hasłem, wpis `user.admin_recovered` w Audit |
| 5.2 | Aktualizacja: `install-service.ps1` z tej samej (albo nowszej) paczki, te same parametry | konta, reguły i wiadomości zostają |
| 5.3 | Restart maszyny | usługa startuje sama, 3.1 = PASS |
| 5.4 | `uninstall-service.ps1` | usługa i reguły zapory usunięte, `C:\ProgramData\HuherkoFakeSMTP` zostaje |
| 5.5 | `uninstall-service.ps1 -RemoveData` (z potwierdzeniem) | katalog danych usunięty |

## Po teście

Jeśli wszystko jest OK, zmień w `raport-bezpieczenstwa.md` sprawę O6 na „zamknięte” z datą, wersją Windows i
numerem paczki. Każdy błąd zgłoś z numerem punktu, wyjściem konsoli i wpisami z Dziennika zdarzeń (bez haseł).
