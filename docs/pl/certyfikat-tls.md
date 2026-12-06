# Certyfikat TLS w panelu administratora

Administrator może podejrzeć i wymienić certyfikat TLS serwera w Web UI, bez edycji plików i bez ponownej instalacji:
zakładka **TLS certificate** (adres `#/tls-certificate`). Zakładka i API są dostępne tylko dla roli Administrator.
Decyzja projektowa: ADR-047 w `docs/customization/ARCHITECTURE-DECISIONS.md`.

## Podgląd bieżącego certyfikatu

Sekcja **Current certificate** pokazuje certyfikat, którego serwer używa przy połączeniach TLS (STARTTLS i TLS od
pierwszego bajtu, SMTP, IMAP i POP3, także dodatkowe listenery):

- **Source** (źródło): wgrany w panelu, magazyn certyfikatów Windows (instalator albo `TlsCertificateStoreThumbprint`),
  plik z konfiguracji (`TlsCertificate`) albo samopodpisany wygenerowany przez program;
- temat, wystawca, okres ważności z liczbą pozostałych dni, nazwy DNS (SAN), odcisk SHA-1 (ten sam, który pokazuje
  Windows), odcisk SHA-256, typ i długość klucza;
- tryb TLS listenerów domyślnych (SMTP i POP3) i nazwa hosta serwera (`HostName`);
- ostrzeżenia: certyfikat wygasł albo wygasa w ciągu 30 dni, nazwa hosta nie występuje w certyfikacie, certyfikat
  samopodpisany, TLS wyłączony w ustawieniach (wtedy certyfikat jest używany tylko przez listenery z TLS).

## Wymiana certyfikatu

1. W sekcji **Replace certificate** wybierz plik `.pfx` albo `.p12` (certyfikat razem z kluczem prywatnym, najwyżej
   256 KB) i wpisz jego hasło (pole maskowane; dla pliku bez hasła zostaw puste).
2. **Check file** sprawdza plik bez żadnej zmiany i pokazuje dane certyfikatu z pliku, błędy i ostrzeżenia.
3. **Use this certificate** zapisuje certyfikat i ustawia go jako certyfikat serwera. Serwery SMTP i IMAP restartują
   się same z nowym certyfikatem (trwa to kilka sekund, trwające sesje SMTP/IMAP są rozłączane); POP3 bierze certyfikat
   przy każdym nowym połączeniu TLS.

Plik jest odrzucany (nic się nie zmienia), gdy:

- nie jest plikiem PFX/PKCS#12 albo hasło jest złe (komunikat nie zdradza, który z tych przypadków zaszedł);
- nie zawiera klucza prywatnego;
- klucz nie jest RSA (co najmniej 2048 bitów) ani ECDSA;
- certyfikat wygasł albo jeszcze nie obowiązuje;
- rozszerzenie Extended Key Usage nie pozwala na uwierzytelnianie serwera (Server Authentication).

Ostrzeżenia (certyfikat i tak można zastosować): krótka ważność (mniej niż 30 dni), inna nazwa hosta niż
`HostName`, certyfikat samopodpisany, kilka certyfikatów z kluczem w jednym pliku (używany jest pierwszy przeznaczony
dla serwera), Key Usage bez podpisu cyfrowego i szyfrowania klucza, wyłączony TLS.

**Włączenie TLS.** Jeśli TLS jest wyłączony (domyślnie `TlsMode=None`), wgrany certyfikat działa dopiero po włączeniu
trybu TLS w **Settings** (SMTP: STARTTLS albo TLS od pierwszego bajtu; POP3 osobno) albo na listenerach z TLS w
zakładce **Listeners**.

## Co dzieje się z plikiem i hasłem

- **Hasło PFX służy tylko do odczytania pliku** w trakcie żądania. Nie jest zapisywane (ani w ustawieniach, ani w
  bazie), nie trafia do logu serwera, dziennika audytu ani odpowiedzi API.
- Certyfikat z kluczem i certyfikatami pośrednimi z pliku jest zapisywany jako
  `<katalog danych>\tls\uploaded-<odcisk>.pfx` **bez hasła**: hasło zapisane obok pliku nie dawałoby żadnej ochrony.
  Plik chroni uprawnienie do katalogu danych: na Windows dziedziczy ACL katalogu danych (konto usługi
  `NT SERVICE\HuherkoFakeSMTP`, SYSTEM i Administratorzy), na Linuksie katalog `tls` ma prawa `0700`, a plik `0600`.
  Kopie zapasowe katalogu danych zawierają więc klucz prywatny i trzeba je chronić tak samo.
- W `<katalog danych>\appsettings.json` zapisywana jest tylko ścieżka: `ServerOptions:TlsManagedCertificate`
  (np. `tls/uploaded-3CDC0C58….pfx`). Poprzednio wgrany plik jest usuwany.
- Dziennik audytu: `settings.tls_certificate.replaced` (temat, wystawca, odcisk, data ważności, poprzednie źródło
  i odcisk, ostrzeżenia), także odrzucona próba (wynik Failure z listą błędów), oraz
  `settings.tls_certificate.restored`. Zwykłe sprawdzenie pliku (**Check file**) nie trafia do audytu.

## Kolejność źródeł i przywrócenie poprzedniego certyfikatu

Serwer wybiera certyfikat w kolejności:

1. wgrany w panelu (`TlsManagedCertificate`),
2. magazyn `LocalMachine\My` po odcisku (`TlsCertificateStoreThumbprint`, tak zapisuje go instalator MSI i
   `install-service.ps1 -TlsCertificatePath`),
3. plik z konfiguracji (`TlsCertificate`, opcjonalnie `TlsCertificatePrivateKey` i `TlsCertificatePassword`),
4. samopodpisany certyfikat generowany w katalogu danych.

Przycisk **Remove uploaded certificate** (widoczny tylko dla certyfikatu wgranego w panelu) usuwa plik i ustawienie;
serwer wraca do źródła z punktów 2–4 (panel pokazuje, do którego, w polu „After removal”).

**Ostatnia akcja wygrywa.** Ponowna instalacja z nowym plikiem PFX (MSI `TLS_PFX_FILE` albo
`install-service.ps1 -TlsCertificatePath`) usuwa `TlsManagedCertificate`, więc działa certyfikat z instalatora.
Aktualizacja bez parametrów TLS albo sama zmiana `TLS_MODE` / `-TlsMode` certyfikatu z panelu nie rusza.

## Kiedy zmiana z panelu jest niedostępna

Gdy ustawienia są zablokowane (`LockSettings=true`, uruchomienie z `--nousersettings` albo katalog danych tylko do
odczytu), panel pokazuje tylko podgląd, a API zwraca 409. Certyfikat zmienia się wtedy w konfiguracji albo instalatorem.

## API (automatyzacja, np. odnawianie certyfikatów)

Wszystkie wywołania wymagają roli Administrator: sesji przeglądarki (z nagłówkiem `X-XSRF-TOKEN`) albo tokenu API
administratora (`Authorization: Bearer …`, patrz [Konfiguracja](konfiguracja.md)). Odpowiedzi mają `Cache-Control: no-store`.

| Metoda i ścieżka | Działanie | Kody |
|---|---|---|
| `GET api/admin/tls-certificate` | stan: źródło, dane certyfikatu, tryby TLS, ostrzeżenia, `canUpload`, `canRestore` | 200 |
| `POST api/admin/tls-certificate/validate` | sprawdzenie pliku bez zmian (multipart: `file`, `password`) | 200, 400 (błędy w `errors`), 413 |
| `POST api/admin/tls-certificate` | sprawdzenie, zapis i zastosowanie (multipart: `file`, `password`); odpowiedź zawiera stan po zmianie w `status` | 200, 400, 409, 413, 500 |
| `DELETE api/admin/tls-certificate` | usunięcie certyfikatu wgranego w panelu, powrót do poprzedniego źródła | 200, 409 |

Przykład (PowerShell 7, token administratora w zmiennej `$token`, hasło PFX wczytane bez echa):

```powershell
$pfxPassword = Read-Host 'Hasło PFX' -AsSecureString | ConvertFrom-SecureString -AsPlainText
Invoke-RestMethod https://poczta-test.example/api/admin/tls-certificate -Method Post `
    -Headers @{ Authorization = "Bearer $token" } `
    -Form @{ file = Get-Item C:\Certyfikaty\nowy.pfx; password = $pfxPassword }
```

Token API z rolą administratora może wymienić certyfikat serwera, więc trzymaj go jak hasło administratora
(krótka ważność, tylko na komputerze, który odnawia certyfikaty).
