# Instalacja i pierwsze uruchomienie

## Wymagania

- Paczka win-x64 z CI (`huherko-fakesmtp-win-x64-<wersja>.zip`) jest self-contained: nie wymaga instalacji .NET.
  Na Windows to zalecana droga, opisana w [Wdrożenie Windows](wdrozenie-windows.md).
- Uruchomienie ze źródeł albo na Linuksie: .NET SDK 11 (`net11.0`) i Node.js 26 LTS (build SPA przez Vite; minimum 20.19).
- Przeglądarka z obsługą `iframe sandbox` i CSP (każda aktualna).

## Build ze źródeł

```bash
dotnet build Huherko.FakeSmtp -c Release          # buduje też ClientApp (npm install + vite build)
cd Huherko.FakeSmtp && dotnet bin/Release/net11.0/Huherko.FakeSmtp.dll
```

Program uruchamiany z `bin` musi mieć katalog roboczy `Huherko.FakeSmtp` (tam jest `wwwroot`). Po przebudowie SPA
pierwszy `dotnet build` może zgłosić nieaktualne statyczne zasoby; drugi build przechodzi.

Paczka Windows: `dotnet publish Huherko.FakeSmtp -c Release -r win-x64 --self-contained -p:PublishSingleFile=true`.

## Katalog danych

Domyślnie `%APPDATA%\HuherkoFakeSMTP` (Windows) albo `~/.config/HuherkoFakeSMTP` (Linux); zmiana: `--baseappdatapath=<katalog>`.
Usługa Windows instalowana skryptem używa `C:\ProgramData\HuherkoFakeSMTP`. W katalogu są:

| Plik | Zawartość | Ochrona |
|---|---|---|
| `database.db` | wiadomości, konta (hash PBKDF2, bez haseł), reguły ACL, listenery, audyt | ACL katalogu |
| `appsettings.json` | ustawienia zapisane z panelu (Settings) | ACL katalogu |
| `bootstrap-token.txt` | jednorazowy token zakładania administratora, tylko gdy go jeszcze nie ma | `0600` / ACL bez dziedziczenia |

## Pierwszy administrator (bootstrap)

Dopóki w bazie nie ma administratora, bootstrap jest otwarty. Po utworzeniu pierwszego administratora zamyka się
na stałe (także gdy administratora później usunięto). Trzy drogi:

1. **CLI (zalecane na serwerze):** `Huherko.FakeSmtp --bootstrap-admin --admin-user admin`. Hasło i potwierdzenie
   tylko ze stdin (interaktywnie bez echa albo dwie linie przekierowane). Argumenty typu `--admin-password` są
   odrzucane. Kody wyjścia: 0 utworzono, 1 błędne dane, 2 bootstrap zamknięty, 64 błąd użycia.
2. **Strona `/setup` z tego samego komputera:** `http://localhost:5000/setup`. Żądanie musi być lokalne (loopback,
   nagłówek `Host` = localhost/IP loopback, bez nagłówków proxy).
3. **Strona `/setup` zdalnie z tokenem:** token z `bootstrap-token.txt` wpisany w formularz (nie w URL).

Polityka haseł: 12–256 znaków, bez spacji na brzegach, bez haseł trywialnych, prostych sekwencji, powtórzeń
i bez loginu w haśle.

Instalator Windows (`install-service.ps1 -AdminUser admin`) robi krok 1 sam.

## Odzyskanie dostępu administratora

Gdy żaden administrator nie może się zalogować (zapomniane hasło, konto wyłączone, zablokowane albo odebrana rola),
uruchom na serwerze, z tym samym katalogiem danych co usługa:

```
Huherko.FakeSmtp --reset-admin-password --admin-user admin [--baseappdatapath=<katalog danych>]
```

Hasło i potwierdzenie tylko ze stdin, jak przy bootstrapie. Konto staje się aktywnym, odblokowanym administratorem
z nowym hasłem (bez wymuszonej zmiany); gdy loginu nie ma, powstaje nowy administrator. Jego sesje Web są
unieważniane, a zdarzenie `user.admin_recovered` trafia do audytu (kanał CLI). Polecenia nie ma w Web ani API:
działa tylko dla kogoś, kto ma dostęp do programu i pliku bazy na serwerze. Kody wyjścia: 0 gotowe, 1 błędne dane,
64 błąd użycia. Działającej usługi nie trzeba zatrzymywać.

## Logowanie

Web UI i całe API wymagają logowania zawsze (`WebAuthenticationRequired` jest ignorowane). Sesja to ciasteczko
`fakesmtp.auth` (HttpOnly, SameSite=Strict, Secure przy HTTPS), ważne 8 h z przesuwaniem. Pięć nieudanych prób
z rzędu blokuje konto na 15 minut (licznik wspólny dla Web, IMAP i POP3). Konto z hasłem tymczasowym musi je
zmienić przy pierwszym logowaniu; do tego czasu nie zaloguje się też przez IMAP/POP3.

## Aktualizacja

Migracje bazy uruchamiają się przy starcie. Przy pierwszym starcie po aktualizacji z upstream istniejące wiadomości
dostają pola ACL w tle (`MessageAclBackfillService`); do tego czasu są niewidoczne dla zwykłych użytkowników.
Na Windows aktualizacja = ponowne uruchomienie `install-service.ps1` z nowej paczki (dane i konta zostają).
Przed aktualizacją zrób kopię `database.db` (najlepiej przy zatrzymanej usłudze).

## Docker

Obraz upstream nadal się buduje (`Dockerfile.linux`), ale fork nie był w nim testowany jako wdrożenie
wieloużytkownikowe. Przy Dockerze: wolumen na katalog danych, `--bootstrap-admin` przez `docker run -i` ze stdin,
a panel za reverse proxy z TLS. Szczegóły w [Znane ograniczenia](ograniczenia.md).

Obrazy (aplikacja jest publikowana jako zależna od frameworka, więc obraz musi zawierać ASP.NET Core Runtime 11):

- Linux: `Dockerfile.linux` (x64) i `Dockerfile.linux.arm64`, baza `mcr.microsoft.com/dotnet/aspnet:11.0`.
- Windows: `Dockerfile.windows.ltsc2025`, baza `mcr.microsoft.com/dotnet/aspnet:11.0-nanoserver-ltsc2025`
  (host Windows Server 2025). Obrazy `ltsc2019` i `ltsc2022` zostały usunięte: Microsoft nie publikuje .NET 11
  dla tych wersji Nano Server, a dotychczasowe pliki bazowały na samym `nanoserver` bez runtime'u .NET, więc
  po przejściu na publikację zależną od frameworka program by w nich nie wystartował.
