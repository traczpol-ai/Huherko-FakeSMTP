# Znane ograniczenia

Stan po etapie 15 (2026-12-04). Pozycje oznaczone **[otwarte]** mają propozycję w
[Raporcie bezpieczeństwa](raport-bezpieczenstwa.md#otwarte-sprawy).

## Dostęp i dane

- **[naprawione, O1] Odbiorcy z koperty.** User bez uprawnienia `CanViewAllRecipients` widzi z koperty tylko adresy
  z nagłówków To/Cc i własne (ADR-037). Jeśli nadawca sam umieścił nagłówek `Bcc:` w treści (większość klientów go
  usuwa przed wysłaniem), nagłówek ten jest częścią wiadomości i jest widoczny w źródle, IMAP i POP3.
  Wiadomości sprzed aktualizacji są uzupełniane przy starcie; do tego czasu User widzi tylko własne adresy.
- **[naprawione, O2] Tokeny API** (decyzja właściciela nr 4, ADR-042): `Authorization: Bearer fakesmtp_…`, wydawane
  w menu „API tokens”. Ograniczenia: ważność najwyżej 365 dni (bez tokenów bezterminowych), najwyżej 20 aktywnych na
  konto, brak zakresów węższych niż konto (token = pełny zakres właściciela), token nie zarządza kontami, regułami
  ACL, tokenami ani hasłem, nie działa w IMAP/POP3/SMTP. Zmiana hasła nie unieważnia tokenów (unieważnia je
  wyłączenie konta, usunięcie konta albo „Revoke”).
- `IsUnread` i usunięcie są globalne (decyzja nr 2): usunięcie przez jednego użytkownika usuwa wiadomość wszystkim.
- Brak reguły „domena odbiorcy” i wildcardów (ADR-006); edytor UI to jedna grupa OR (pełny model przez API).
- Wiadomości z importu `.eml` i IMAP APPEND nie mają prawdziwej koperty ani połączenia SMTP, więc reguły koperty,
  IP i listenera ich nie widzą.
- Upstreamowy `PunyCodeReplacer` psuje domeny IDN z myślnikiem w etykiecie ACE w starych wiadomościach
  (sprzed forka); nowe wiadomości mają poprawne pola ACL.
- Sesje SMTP i log serwera widzi tylko Administrator (log sesji obejmuje całe połączenie, także cudze wiadomości).

## Uwierzytelnianie i sesje

- **[częściowo, O3] SMTP AUTH:** konta z bazy działają (PLAIN i LOGIN, ta sama blokada co Web/IMAP/POP3; ADR-040).
  Przestarzała lista `ServerOptions.Users` (hasła jawnym tekstem w pliku) nadal działa dla loginów, których nie ma
  w bazie, a diagnostyka ostrzega, dopóki zawiera hasła. CRAM-MD5 działa tylko dla tej listy (wymaga hasła jawnym
  tekstem). SMTP domyślnie przyjmuje pocztę bez uwierzytelnienia (`AuthenticationRequired=false`).
- **[O5, ostrzeżenie] IMAP/POP3 bez TLS:** domyślne listenery IMAP i POP3 są bez TLS (jak upstream; domyślnie
  włączone na portach 143 i 110 i dostępne z sieci, bo `AllowRemoteConnections=true`), więc hasła kont (te same co do
  panelu) idą otwartym tekstem, jeśli klient łączy się z sieci. Domyślne ustawienia nie zostały zmienione (zmiana
  zepsułaby istniejące instalacje); zamiast tego log startu i diagnostyka ostrzegają o każdym takim listenerze
  (ADR-041). Rozwiązanie: dodatkowy listener z TLS i wyłączenie domyślnego (puste `ImapPort`/`Pop3Port`,
  w instalatorze Windows `-DisableImap`/`-DisablePop3`), bind na 127.0.0.1 albo zapora tylko na zaufaną sieć.
- Skradzione ciasteczko sesji jest ważne do wylogowania tej sesji, 8 h bezczynności albo zmiany `SecurityStamp`
  (hasło, rola, uprawnienia, wyłączenie konta). Od O8 wylogowanie unieważnia sesję po stronie serwera (ADR-038).
  Po aktualizacji do wersji z O8 każdy musi zalogować się ponownie (stare ciasteczka nie mają identyfikatora sesji).
- Sesja IMAP konta wyłączonego w trakcie zostaje połączona, ale widzi pusty widok; POP3 rozłącza.
- Otwarte połączenie SignalR zdegradowanego administratora dostaje zdarzenia sesji/logu do ponownego połączenia.
- Cache przeglądarki może zawierać treść wiadomości po wylogowaniu (odpowiedzi są `private`, nie `no-store`).
- Brak odzyskania dostępu, gdy wszyscy administratorzy zostali utraceni: bootstrap zamyka się na stałe. Ochrona
  przed tym: nie da się usunąć ani wyłączyć ostatniego aktywnego administratora; drugi administrator jako zapas.
- Brak MFA i SSO.

## Audyt

- Append-only chroni przed kodem aplikacji, nie przed osobą z dostępem do pliku bazy (brak łańcucha hashy).
- Odczyt wiadomości nie jest audytowany.

## Wdrożenie i platformy

- Skrypty Windows nie były uruchomione na prawdziwym Windows (usługa, ACL, zapora); workflow CI z testem `smoke`
  nie był uruchomiony, bo fork nie ma remote na GitHubie.
- Tylko PowerShell 7+.
- Jeden certyfikat TLS dla wszystkich listenerów; brak wyboru certyfikatu ze Store w panelu (etap 13 pominięty).
- Zapora nie śledzi listenerów automatycznie (`update-firewall-rules.ps1` po zmianie).
- Aplikacja Desktop (Windows, WebView), TUI (`--tui`, pełny dostęp lokalny) i obrazy Docker nie były testowane
  w trybie wieloużytkownikowym. TUI nie ma kontroli ról (lokalny operator).
- Brak instalatora MSI (zip + PowerShell).

## Testy

- `New.LumiSoft.Net.Tests` (`netcoreapp3.1`) i `Huherko.FakeSmtp.Desktop.Tests` (Windows) nie są uruchamiane.
- 6 testów `Rnwood.SmtpServer.Tests` wymaga IPv6 i drugiego interfejsu sieciowego; w kontenerze bez IPv6 są czerwone
  (stan bazowy upstream, nie regresja).
- `npm run lint` ma 3 błędy w plikach konfiguracyjnych upstream (stan bazowy).

## Zależności

- **[otwarte]** Build zgłasza znane podatności w zależnościach upstream: AngleSharp 1.4.0 (moderate),
  MailKit 4.15.1 (moderate), System.Security.Cryptography.Pkcs 10.0.0 (moderate i high). Wymaga aktualizacji pakietów.
