# Role, użytkownicy i reguły ACL

## Role

| Rola | Widzi | Może |
|---|---|---|
| **Administrator** | wszystkie wiadomości, mailboxy, sesje SMTP, log serwera | wszystko: użytkownicy, reguły, ustawienia, listenery, relay, import, audyt, diagnostyka, wyłączenie sanitizacji HTML |
| **User** | tylko wiadomości w swoim zakresie ACL | czytać; oznaczać jako przeczytane i usuwać **tylko gdy administrator nada uprawnienie** i tylko w zakresie |

Jedna rola na konto. Szczegółowe uprawnienia User (decyzja właściciela nr 1), domyślnie wyłączone:

- `CanMarkMessagesRead` — oznaczanie jako przeczytane (Web: `markRead`, `markAllRead`; IMAP: `\Seen`).
- `CanViewAllRecipients` — widoczność wszystkich odbiorców z koperty SMTP (BCC i adresaci dostarczeni do innych
  osób) w liście, widoku, wyszukiwaniu i sortowaniu. Domyślnie wyłączone: User widzi z koperty tylko adresy
  z nagłówków To/Cc i własne adresy z reguł `RECIPIENT_EMAIL`. IMAP i POP3 zwracają treść wiadomości, w której koperty
  nie ma, więc działają tak samo bez względu na uprawnienie. Zmiana jest audytowana (`user.updated`) i unieważnia sesje.
- `CanDeleteMessages` — usuwanie (Web: `DELETE`, `DELETE *`; IMAP: `\Deleted`; POP3: `DELE`, gdy `Pop3DeleteEnabled`).

Stan „przeczytane” i usunięcie są **globalne** dla wiadomości (decyzja nr 2): usunięcie przez jednego użytkownika
usuwa wiadomość także innym, którzy ją widzą.

## Zarządzanie kontami (zakładka Users, `api/admin/users`)

- Administrator zakłada konto z hasłem tymczasowym; konto musi je zmienić przy pierwszym logowaniu
  (`MustChangePassword`). To samo po resecie hasła. Serwer nigdy nie zwraca ani nie loguje haseł.
- Zmiana roli, uprawnień, wyłączenie konta lub reset hasła unieważnia istniejące sesje od następnego żądania
  (nowy `SecurityStamp`); IMAP/POP3 sprawdzają konto przy każdym poleceniu.
- Ochrona: nie można odebrać sobie roli, wyłączyć ani usunąć siebie, ani zdegradować/wyłączyć/usunąć ostatniego
  aktywnego administratora.
- Odblokowanie konta po 5 nieudanych logowaniach: przycisk „Unlock” albo odczekanie 15 minut.

## Reguły dostępu (przycisk „Access rules”, `api/admin/users/{id}/access-rules`)

Użytkownik bez reguł nie widzi niczego. Reguły nie dotyczą Administratora. Edytor w UI to jedna grupa reguł
łączonych **OR**; API przyjmuje też pełny model (grupy AND/OR, zagnieżdżenie do 4 poziomów).

| Typ | Wartość | Pasuje, gdy |
|---|---|---|
| `RECIPIENT_EMAIL` | `alice@firma.pl` | adres był odbiorcą z koperty (RCPT TO) **dostarczonym do tej kopii** wiadomości (BCC też) |
| `ENVELOPE_SENDER` | `robot@build.firma.pl` | nadawca z koperty (MAIL FROM) |
| `HEADER_FROM` | `ceo@firma.pl` | pierwszy adres z nagłówka From |
| `SENDER_DOMAIN` | `firma.pl` lub `@firma.pl` | domena nadawcy z koperty **lub** z nagłówka From (decyzja nr 3), bez subdomen |
| `SOURCE_IP` | `192.0.2.10`, `2001:db8::10` | adres IP klienta SMTP |
| `SOURCE_IP_SUBNET` | `10.20.0.0/16` | IP klienta w podsieci (tylko postać kanoniczna; `10.20.1.7/16` jest odrzucane z podpowiedzią) |
| `SMTP_LISTENER` | `2526` albo `10.0.0.5:2526` | wiadomość przyszła na ten port (i adres) |

Zasady:

- Wartości są normalizowane jak dane wiadomości: małe litery, IDN w Unicode, IPv4-mapped = IPv4. Bez wildcardów
  i wyrażeń regularnych (`*` to zwykły znak). Domenę odbiorcy obsługuje się regułą na konkretne adresy albo routingiem
  do mailboxa i regułą na nadawcę/listener.
- Wartość, której nie ma w danych wiadomości (np. import `.eml` nie ma prawdziwej koperty, IMAP APPEND nie ma
  połączenia SMTP), nie pasuje do reguły tego typu. Import `.eml` pasuje do `HEADER_FROM` i domeny z nagłówka.
- Zmiana reguł działa od następnego żądania Web, następnego polecenia IMAP/POP3, bez wylogowania; otwarty panel
  użytkownika odświeża listę sam. W IMAP zmienia się UIDVALIDITY wirtualnego INBOX.
- „Preview what the user sees” pokazuje liczbę, nieprzeczytane, mailboxy i 10 najnowszych wiadomości dla reguł
  zapisanych albo dopiero edytowanych (bez zapisu). Podgląd używa tego samego filtra co egzekwowanie.
- Zapis zastępuje całe drzewo reguł użytkownika w jednej transakcji; `expectedVersion` chroni przed nadpisaniem
  zmian innego administratora (409).

## Jak zakres działa w poszczególnych kanałach

| Kanał | User | Administrator |
|---|---|---|
| Web UI / API (cookie albo token API) | listy, liczniki, wyszukiwanie, mailboxy i foldery tylko z wiadomościami w zakresie; wiadomość spoza zakresu na każdym endpoincie `{id}` = **404 jak nieistniejąca** | wszystko |
| IMAP | konto z bazy (`LOGIN`); jeden wirtualny folder `INBOX` ze wszystkimi wiadomościami w zakresie (ze wszystkich mailboxów); APPEND, COPY, CREATE/DELETE/RENAME = `NO [NOPERM]` | mailbox jak w upstream (`Default`), wszystkie foldery i operacje |
| POP3 | konto z bazy (`USER`/`PASS`); maildrop = zakres w chwili logowania; `DELE` domyślnie wyłączone | INBOX mailboxa `Default` |
| SignalR (odświeżanie panelu) | zdarzenia o wiadomości tylko do użytkowników, których zakres ją obejmuje; zdarzenia sesji i logu tylko do administratorów | wszystkie |
| Sesje SMTP, log serwera | brak dostępu | pełny |

Spójność kanałów sprawdza test przekrojowy `Acl/CrossChannelAclMatrixTests` (każdy typ reguły, te same wiadomości
przez Web, IMAP, POP3 i SignalR, IDOR na każdym endpoincie).

## Dla użytkownika

- Logujesz się do panelu, IMAP i POP3 tym samym loginem i hasłem. Hasło zmieniasz w menu „Change password”.
- Do skryptów i CI utwórz token w menu „API tokens” (pokazywany raz) i wysyłaj go w nagłówku
  `Authorization: Bearer <token>`, np. `curl -H "Authorization: Bearer $TOKEN" http://127.0.0.1:5000/api/messages`.
  Token widzi to samo co Ty (rola, uprawnienia, reguły). Bez cookie nie jest potrzebny nagłówek antiforgery.
  Nie da się nim zarządzać kontami, regułami, tokenami ani zmienić hasła. Nieużywany token unieważnij („Revoke”);
  administrator widzi tokeny każdego konta (Users → API tokens) i może je unieważnić.
- Gdy administrator nadał Ci uprawnienie do usuwania, możesz zaznaczyć wiele wiadomości na liście i usunąć je
  naraz (**Delete (N)**, `POST /api/messages/bulk/delete`). Usuwane są tylko wiadomości z Twojego zakresu
  ([szczegóły](funkcje-z-upstream.md)).
- W kliencie pocztowym widzisz jeden folder INBOX. Nie możesz tworzyć folderów ani wrzucać wiadomości.
- Jeśli nie widzisz wiadomości, której się spodziewasz, poproś administratora o sprawdzenie reguł („Preview”).
- Kolumna **To**, pole BCC i „Delivered to” pokazują z koperty SMTP tylko adresy, które są w nagłówkach To/Cc
  wiadomości, oraz Twoje własne adresy (z reguł `RECIPIENT_EMAIL`). Pozostali adresaci, w tym ukryci (BCC), są
  niewidoczni, także w wyszukiwaniu i sortowaniu. Administrator może nadać uprawnienie „Can see all recipients”.
