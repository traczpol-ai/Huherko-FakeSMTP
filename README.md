# <img src='Huherko.FakeSmtp/ClientApp/public/logo.svg' alt='Huherko FakeSMTP'/>

**Huherko FakeSMTP: kontrolowany serwer pocztowy do testów (mail sink) z kontami użytkowników i regułami dostępu.**

Huherko FakeSMTP przyjmuje pocztę wysyłaną przez testowane aplikacje (SMTP) i pokazuje ją w przeglądarce, przez
IMAP, POP3 i REST API. Nic nie wychodzi na zewnątrz, dopóki administrator wprost tego nie włączy. W odróżnieniu od
zwykłych „fałszywych serwerów SMTP” jeden serwer może obsłużyć wiele zespołów: każdy użytkownik widzi tylko te
wiadomości, do których dał mu dostęp administrator.

## Funkcje

| Obszar | Co daje |
|---|---|
| **Logowanie i konta** | logowanie do panelu (cookie `HttpOnly`, `SameSite=Strict`), polityka haseł, blokada po nieudanych próbach, wylogowanie unieważniające sesję, pierwszy administrator przez CLI albo stronę `/setup` z jednorazowym tokenem |
| **Role** | `Administrator` (wszystko) i `User` (tylko wiadomości w swoim zakresie); oznaczanie jako przeczytane i usuwanie tylko z uprawnieniem nadanym przez administratora |
| **Reguły dostępu (ACL)** | zakres wiadomości użytkownika z reguł: odbiorca, nadawca, domena nadawcy (koperta i nagłówek), adres IP klienta (także CIDR), listener SMTP; grupy reguł AND/OR; podgląd skutków przed zapisem |
| **Ta sama kontrola wszędzie** | reguły działają w panelu WWW, REST API, IMAP, POP3 i powiadomieniach na żywo (SignalR); wiadomość spoza zakresu wygląda jak nieistniejąca |
| **Tokeny API** | `Authorization: Bearer fakesmtp_…` dla automatyzacji i CI; token działa w imieniu właściciela, z datą ważności i możliwością odwołania |
| **Listenery** | domyślne porty SMTP/IMAP/POP3 i dodatkowe listenery (inny port, adres, TLS) zarządzane z panelu, z kontrolą konfliktów i wycofaniem zmian |
| **Relay** | wysyłka na zewnątrz (relay, odpowiedź, nowa wiadomość, przekazywanie) domyślnie **wyłączona**; włącza ją tylko administrator, a co i dokąd wychodzi, określają wyłącznie jego reguły relay (bez reguł nic nie wychodzi) |
| **Bezpieczny podgląd HTML** | HTML wiadomości oczyszczany listą dozwolonych elementów i wyświetlany w izolowanej ramce z CSP; surowy HTML tylko dla administratora |
| **Audyt** | dziennik zdarzeń bezpieczeństwa i administracji (logowania, konta, reguły, ustawienia, tokeny), tylko do dopisywania, z eksportem CSV i retencją |
| **Diagnostyka** | stan listenerów, bazy i ustawień w panelu administratora |
| **Instalacja na Windows** | paczka `huherko-fakesmtp-win-x64` (bez instalowania .NET) i skrypty PowerShell 7+: usługa `HuherkoFakeSMTP` na koncie wirtualnym, ACL katalogów, reguły zapory tylko dla używanych portów, weryfikacja, aktualizacja i deinstalacja |

Zachowane funkcje bazowe: wiele skrzynek z regułami przydziału, podgląd MIME, raport zgodności HTML, log sesji
SMTP, TLS (STARTTLS i implicit, automatyczny certyfikat), skrypty symulujące błędy, tryb ciemny, Swagger
(`/api`) i tryb terminalowy (TUI).

## Szybki start

Instalacja jako usługa Windows (PowerShell 7+ jako administrator, z rozpakowanej paczki):

```powershell
Expand-Archive .\huherko-fakesmtp-win-x64-*.zip -DestinationPath .\HuherkoFakeSMTP; cd .\HuherkoFakeSMTP
.\deploy\install-service.ps1 -AdminUser admin
```

Uruchomienie ze źródeł (.NET SDK 11, Node.js):

```bash
dotnet build Huherko.FakeSmtp -c Release
cd Huherko.FakeSmtp && dotnet bin/Release/net11.0/Huherko.FakeSmtp.dll
printf '%s\n%s\n' "$HASLO" "$HASLO" | dotnet bin/Release/net11.0/Huherko.FakeSmtp.dll --bootstrap-admin --admin-user admin
```

Domyślnie panel słucha na `http://127.0.0.1:5000`, SMTP na porcie 25. Na Windows usługa trzyma dane
w `C:\ProgramData\HuherkoFakeSMTP`, a program w `C:\Program Files\HuherkoFakeSMTP`.

## Dokumentacja

Pełna dokumentacja po polsku: [docs/pl/README.md](docs/pl/README.md).

- [Instalacja i pierwsze uruchomienie](docs/pl/instalacja.md)
- [Konfiguracja](docs/pl/konfiguracja.md)
- [Role, użytkownicy i reguły ACL](docs/pl/role-i-acl.md)
- [Listenery](docs/pl/listenery.md)
- [Relay i wysyłka](docs/pl/relay.md)
- [Audyt, retencja i diagnostyka](docs/pl/audyt.md)
- [Wdrożenie na Windows](docs/pl/wdrozenie-windows.md) i [ręczny test na Windows](docs/pl/windows-test-reczny.md)
- [Znane ograniczenia](docs/pl/ograniczenia.md) i [raport bezpieczeństwa](docs/pl/raport-bezpieczenstwa.md)

Dokumentacja techniczna po angielsku (pełna lista ustawień, TLS, API, TUI) jest w [docs/](docs/README.md),
a decyzje projektowe i historia prac w [docs/customization/](docs/customization/).

## Licencja i pochodzenie

Huherko FakeSMTP powstał na bazie projektu open source smtp4dev i jest rozpowszechniany na licencji
BSD 3-Clause. Pełny tekst licencji z notą „Copyright (c) 2009-2018, smtp4dev project contributors” jest
w [LICENSE.md](LICENSE.md) i w każdej paczce, a także w oknie „O programie”. Autorzy smtp4dev nie odpowiadają
za tę wersję i jej nie popierają.

**Wesprzyj projekt źródłowy.** Bez smtp4dev i pracy jego autorów Huherko FakeSMTP by nie powstał. Jeśli ten
program Ci się przydaje, rozważ wsparcie autora smtp4dev:
[Patreon](https://www.patreon.com/bePatron?u=38204828) albo [PayPal](https://www.paypal.me/rnwood).

Biblioteki w katalogach `smtpserver/` i `imapserver/` mają własne licencje (`smtpserver/LICENSE.md`,
`imapserver/New.LumiSoft.Net/license.txt`).
