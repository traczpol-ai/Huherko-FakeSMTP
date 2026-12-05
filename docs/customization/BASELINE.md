# BASELINE (etap 1)

Zamrożony stan testów upstream przed jakąkolwiek zmianą kodu aplikacji. Każdy kolejny etap porównuje wyniki z tą tabelą: nowy czerwony test = regresja.

## Kod

- Gałąź: `feature/multi-user-access-control`
- Kod aplikacji = upstream `efbf4b29` (2026-11-21, `chore(deps): update dependency coverlet.collector to 8.0.1 (#2121)`), bez zmian. Gałąź zawiera wyłącznie dokumenty w `docs/customization/`.
- Data pomiaru: 2026-12-03

## Środowisko

| Element | Wersja |
|---|---|
| System | Ubuntu 24.04.5 LTS, x64, 4 vCPU, 15 GB RAM (kontener chmurowy) |
| .NET SDK | 10.0.115 (pakiet Ubuntu `dotnet-sdk-10.0`, noble-updates), runtime 10.0.15, ASP.NET Core 10.0.15, MSBuild 18.0.37 |
| Node / npm | 22.23.5 / 10.9.9 |
| Przeglądarka E2E | Microsoft.Playwright 1.57.0 (oczekuje Chromium rev. 1200 / 143.0.7499.4); użyto preinstalowanego Chromium for Testing 158.0.8127.36 podpiętego jako rev. 1200 (CDN Playwright zablokowany w kontenerze) |
| Sieć | brak IPv6 w jądrze kontenera, jeden adres IPv4 (192.0.2.2) |

## Wyniki

| Krok | Polecenie | Wynik | Czas |
|---|---|---|---|
| Restore | `dotnet restore Huherko.FakeSmtp/Huherko.FakeSmtp.csproj` | OK (ostrzeżenia NU1902/NU1903 o podatnościach: AngleSharp 1.4.0, MailKit 4.15.1, System.Security.Cryptography.Pkcs 10.0.0) | 49 s |
| Build | `dotnet build Huherko.FakeSmtp/Huherko.FakeSmtp.csproj` (z `npm install` + `vite build`) | **OK**, 0 błędów, 28 ostrzeżeń (m.in. SYSLIB0057, NU1902/1903, NU1510, CS0618) | 72 s |
| SmtpServer | `dotnet test smtpserver/Rnwood.SmtpServer.Tests -c Release` | 231 passed, **6 failed**, 1 skipped (238) | 9 s |
| HuherkoFakeSMTP bez E2E | `dotnet test Huherko.FakeSmtp.Tests -c Release --filter "FullyQualifiedName!~E2E"` | 174 passed, **1 failed**, 1 skipped (176) | 3 min 27 s |
| HuherkoFakeSMTP E2E + MemoryLeak | `FAKESMTP_E2E_ARGS=--disableipv6 dotnet test Huherko.FakeSmtp.Tests -c Release --filter "FullyQualifiedName~E2E\|FullyQualifiedName~MemoryLeak"` | **53 passed**, 0 failed, 1 skipped (54) | 4 min 39 s |
| LumiSoft IMAP | `dotnet test imapserver/New.LumiSoft.Net.Tests` | **nie uruchomione**: projekt celuje w `netcoreapp3.1`, brak runtime 3.1 (roll-forward też przerywa testhost). CI upstream też tego projektu nie uruchamia. | — |
| Desktop | `Huherko.FakeSmtp.Desktop.Tests` | nie uruchamiane (tylko Windows) | — |
| Frontend lint | `npm run lint` w `ClientApp` | **3 errors, 34 warnings** (errors: `'module' is not defined` w `jest.config.js`, `src/jest.config.js`, `src/babel.config.js`) | 2 s |
| Frontend jest | `npx jest` | **nie działa**: konfiguracja CommonJS w pakiecie `"type": "module"`; w `src/` brak plików testów | — |

E2E według klas: WebUI_Routing 14, ImapFolders 9, WebUI_CheckMessageIsReceivedAndDisplayed 6, WebUI_CheckMessageBodyEncodings 4, DarkModeRendering 4, Pop3_RetrieveAnd_Delete 3, ImapAppend 3, Imap_EmptyFolder 2, pozostałe po 1 (SearchMessages, UrlEnvVar, UTF8, HtmlSanitization, EmlImport, Imap_OlderSearch, Imap_MessagesAvailable, MemoryLeak QuickCI).

## Znane czerwone testy (środowiskowe, nie regresje)

Wszystkie wynikają z braku IPv6 i braku drugiego interfejsu sieciowego w kontenerze:

- `Rnwood.SmtpServer.Tests.ServerTests.Start_CanConnect` ×3 (warianty `testIpV6: True`): `SocketException: Address family not supported by protocol`.
- `Rnwood.SmtpServer.Tests.ServerTests.Start_CanNotConnect` ×3 (warianty `testRemoteConnection: True`): brak adresu innego niż loopback (`Sequence contains no matching element`) lub brak IPv6, więc oczekiwany `SocketException` nie występuje.
- `Huherko.FakeSmtp.Tests.MemoryLeakStressTests.MessageSearchStressTest_QuickCI_ShouldNotLeakMemory` bez `--disableipv6`: serwer IMAP nie startuje (patrz niżej), test czeka 180 s na port IMAP i pada. Z `FAKESMTP_E2E_ARGS=--disableipv6` przechodzi.

Pominięte z założenia upstream: `MessageSearchStressTest_ShouldNotLeakMemory` (`Skip = "Long running test"`), `StartOnInusePort_StartupExceptionThrown` (`SkippableFact`).

## Obserwacje do dalszych etapów

- Serwer IMAP nie ma fallbacku na IPv4, gdy IPv6 jest niedostępne (POP3 i SMTP go mają): `ImapServer.cs` dodaje `IPv6Any`, a `TCP_Server.StartListen` rzuca `SocketException (97)` i IMAP nie wstaje. Obejście: `--disableipv6`. Kandydat na drobną poprawkę upstream (osobny PR, nie w tym forku bez decyzji właściciela). **Forka dotyczy już tylko historycznie:** w etapie 8 IMAP wykrywa brak IPv6 i startuje na IPv4 (ADR-025).
- Lint frontendu nie jest zielony w upstream (3 błędy w plikach konfiguracyjnych), a jest wymieniony w `AGENTS.md` jako krok walidacji. Baseline: 3 errors / 34 warnings; nasze zmiany nie mogą tego zwiększać.
- Projekt `New.LumiSoft.Net.Tests` jest martwy w CI (`netcoreapp3.1`).

## Jak odtworzyć w kontenerze chmurowym

```bash
apt-get install -y dotnet-sdk-10.0            # dot.net / builds.dotnet.microsoft.com są zablokowane
mkdir -p ~/pw-1200 && ln -s /opt/pw-browsers/chromium-1243 ~/pw-1200/chromium-1200 \
  && ln -s /opt/pw-browsers/chromium_headless_shell-1243 ~/pw-1200/chromium_headless_shell-1200
export PLAYWRIGHT_BROWSERS_PATH=~/pw-1200 FAKESMTP_E2E_ARGS=--disableipv6
```

Na maszynie z IPv6 i oficjalnym Chromium 1200 (`playwright.ps1 install chromium`) oczekiwany wynik to 0 czerwonych testów w SmtpServer i HuherkoFakeSMTP bez obejść.
