# Wysyłka przez API, import, zaznaczanie wielu wiadomości i tryb ciemny

Funkcje przejęte jako pomysły z projektu smtp4dev (issues #2156, #2158 i PR #2103, #2104, #2114), napisane od nowa
pod model uprawnień Huherko FakeSMTP (ADR-049). Żadna z nich nie poszerza zakresu dostępu: każde żądanie przechodzi
przez reguły ACL użytkownika i reguły relay administratora.

## Odpowiedź: pole Do bierze nagłówek Reply-To

Przy **Reply** pole Do dostaje adres z nagłówka `Reply-To`, a gdy go nie ma, nadawcę. **Reply All** dokłada adresatów
z nagłówka To. Wcześniej (błąd odziedziczony z smtp4dev, issue #2158) w polu Do lądowała treść pierwszego innego
nagłówka, zwykle `Received` z datą.

## Zaznaczanie wielu wiadomości

Na liście wiadomości jest kolumna z polami wyboru, gdy użytkownik może usuwać wiadomości albo jest administratorem.

- **Delete (N)** usuwa wszystkie zaznaczone wiadomości po potwierdzeniu. Wymaga uprawnienia „Can delete messages”,
  które nadaje administrator (to samo co przy jednej wiadomości). Usuwane są tylko wiadomości z zakresu ACL
  użytkownika; cudze są pomijane tak, jakby nie istniały.
- **Relay (N)…** (tylko administrator) przekazuje zaznaczone wiadomości. Puste pole adresów = pierwotni odbiorcy
  każdej wiadomości. Każda wiadomość przechodzi przez [reguły relay](relay.md) osobno; panel pokazuje, ile wyszło,
  a ile zostało zablokowanych lub się nie udało.
- Bez zaznaczenia przyciski działają jak dawniej, na otwartej wiadomości. Zaznaczenie obejmuje bieżącą stronę listy.

API (do skryptów, też z tokenem):

| Metoda | Ścieżka | Uprawnienie | Treść | Odpowiedź |
|---|---|---|---|---|
| `POST` | `/api/messages/bulk/delete` | „Can delete messages” | `{ "ids": ["…", "…"] }` | `{ "deleted": [...], "notFound": [...] }` |
| `POST` | `/api/messages/bulk/relay` | Administrator | `{ "ids": [...], "overrideRecipientAddresses": ["a@x"] }` | `{ "results": [{ "id", "status", "detail" }] }` |

`status` to `relayed`, `blocked` (reguły relay albo relay wyłączony), `failed` (błąd serwera SMTP) albo `notFound`.
Jedno żądanie obejmuje najwyżej 500 wiadomości (więcej albo pusta lista = `400`). Każde usunięcie i każdy relay
trafia do audytu osobno.

## Tryb ciemny: kolory podglądu

W trybie ciemnym podgląd wiadomości (HTML bez własnej obsługi trybu ciemnego oraz tekst) jest domyślnie odwracany
kolorami, żeby nie świecił bielą. To zmienia wygląd wiadomości (np. czerwone logo staje się turkusowe).
Przełącznik **Invert colours** na pasku podglądu (widoczny tylko w trybie ciemnym) wyłącza odwracanie; ustawienie
jest zapamiętywane w przeglądarce. To samo jest w Settings → User Settings → „Invert message preview colours in
dark mode”. Domyślną wartość dla nowych przeglądarek ustawia `ClientOptions:InvertPreviewInDarkMode`
(`true`) w `appsettings.json`. Filtr działa na elemencie podglądu, więc izolacja HTML (sandbox i CSP) się nie zmienia.

## Własne nagłówki w wysyłce (`POST /api/messages/send`)

Do zwykłej wysyłki (tylko administrator, także tokenem API administratora) można dodać własne nagłówki parametrem
`header` w adresie, powtarzanym dla kolejnych nagłówków, w postaci `Nazwa: wartość`:

```bash
curl -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: text/html" \
  --data '<p>Treść</p>' \
  "http://127.0.0.1:5000/api/messages/send?from=qa@moja-firma.test&to=dev@klient.test&subject=Test&deliverToAll=false&header=X-Test-Run%3A%2042&header=Reply-To%3A%20support%40moja-firma.test"
```

Nie można podać nagłówków, które opisują nadawcę, adresatów, ślad transportu albo budowę MIME: `From`, `Sender`,
`To`, `Cc`, `Bcc`, `Resent-*`, `Return-Path`, `Delivered-To`, `X-Original-To`, `Subject`, `Message-ID`, `Date`,
`MIME-Version`, `Content-*`, `Received`, `Received-SPF`, `Authentication-Results`, `ARC-*`, `DKIM-Signature`.
Taki nagłówek, nazwa z niedozwolonymi znakami, wartość z przejściem do nowej linii (próba wstrzyknięcia nagłówka)
albo ponad 998 znaków i ponad 50 nagłówków dają `400` z opisem przy polu `header`. Dzięki temu reguły relay widzą
tego samego nadawcę, który trafia do wiadomości.

## Wysyłka gotowej wiadomości (`POST /api/messages/send/raw`)

Cały plik `.eml` (`Content-Type: message/rfc822`, najwyżej 50 MB) wychodzi bez zmian treści. Tylko administrator
(sesja albo token API administratora).

```bash
curl -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: message/rfc822" \
  --data-binary @wiadomosc.eml "http://127.0.0.1:5000/api/messages/send/raw"
```

- `from` (opcjonalnie): nadawca koperty (MAIL FROM). Domyślnie nagłówek `Sender`, potem pierwszy adres `From`.
- `to` (opcjonalnie): odbiorcy koperty (RCPT TO), po przecinku. Domyślnie wszyscy z `To`, `Cc` i `Bcc`.
- Nagłówek `Bcc` nie jest wysyłany. Brakujący `Message-ID` uzupełnia serwer.

Bramki są te same co przy Compose ([relay.md](relay.md)): zgoda na relay, co najmniej jedna reguła i reguła
`FORWARD` o zakresie `MANUAL` albo `BOTH` dla każdego odbiorcy koperty. Dodatkowo **każdy nadawca osobno**
(koperta, `From`, `Sender`) musi przejść reguły, więc nie da się wysłać wiadomości z `From: prezes@bank.test`,
podając w kopercie dozwolony adres. Nagłówki `Received` z pliku nie są brane pod uwagę (warunki `RELAY_HOST`
i `RELAY_IP` dotyczą tylko poczty odebranej). Odpowiedzi: `200`, `400` (zły plik, brak nadawcy lub odbiorców,
zły adres), `403` (nie administrator), `409` (relay wyłączony albo zablokowane przez reguły). Każda próba jest
w audycie (`message.relayed`, `kind` = `raw`).

## Import `.eml` do wybranego folderu

Przycisk **Import** importuje pliki do skrzynki i folderu wybranych na liście (np. **Sent**). W API:
`PUT /api/messages?mailboxName=Default&folderName=Sent` z treścią `message/rfc822` (tylko administrator).

- Skrzynka i folder muszą istnieć (`INBOX` bez względu na wielkość liter). Inaczej `400`; nie powstaje już skrzynka
  bez folderów, jak dawniej przy literówce w nazwie.
- Bez `folderName` wiadomość trafia do `INBOX`. Wiadomość w `Sent` jest od razu oznaczona jako przeczytana.
- Import jest w audycie (`message.imported` ze skrzynką i folderem).
- Zaimportowana wiadomość podlega ACL jak każda inna. Koperta pliku `.eml` jest niezaufana, więc reguły
  `RECIPIENT_EMAIL`, `ENVELOPE_SENDER` i adres IP jej nie obejmują; użytkownik zobaczy ją przez regułę `HEADER_FROM`
  albo `SENDER_DOMAIN` (patrz [role-i-acl.md](role-i-acl.md)).
