# BASELINE (stage 1)

The frozen state of the upstream tests before any change to the application code. Every later stage compares its results with this table: a new red test = a regression.

## Code

- Branch: `feature/multi-user-access-control`
- Application code = upstream `efbf4b29` (2026-11-21, `chore(deps): update dependency coverlet.collector to 8.0.1 (#2121)`), unchanged. The branch contained only documents in `docs/customization/`.
- Measurement date: 2026-12-03

## Environment

| Item | Version |
|---|---|
| System | Ubuntu 24.04.5 LTS, x64, 4 vCPU, 15 GB RAM (cloud container) |
| .NET SDK | 10.0.115 (Ubuntu package `dotnet-sdk-10.0`, noble-updates), runtime 10.0.15, ASP.NET Core 10.0.15, MSBuild 18.0.37 |
| Node / npm | 22.23.5 / 10.9.9 |
| E2E browser | Microsoft.Playwright 1.57.0 (expects Chromium rev. 1200 / 143.0.7499.4); the pre-installed Chromium for Testing 158.0.8127.36 was attached as rev. 1200 (the Playwright CDN is blocked in the container) |
| Network | no IPv6 in the container kernel, one IPv4 address (192.0.2.2) |

## Results

| Step | Command | Result | Time |
|---|---|---|---|
| Restore | `dotnet restore Huherko.FakeSmtp/Huherko.FakeSmtp.csproj` | OK (NU1902/NU1903 vulnerability warnings: AngleSharp 1.4.0, MailKit 4.15.1, System.Security.Cryptography.Pkcs 10.0.0) | 49 s |
| Build | `dotnet build Huherko.FakeSmtp/Huherko.FakeSmtp.csproj` (with `npm install` + `vite build`) | **OK**, 0 errors, 28 warnings (among them SYSLIB0057, NU1902/1903, NU1510, CS0618) | 72 s |
| SmtpServer | `dotnet test smtpserver/Rnwood.SmtpServer.Tests -c Release` | 231 passed, **6 failed**, 1 skipped (238) | 9 s |
| HuherkoFakeSMTP without E2E | `dotnet test Huherko.FakeSmtp.Tests -c Release --filter "FullyQualifiedName!~E2E"` | 174 passed, **1 failed**, 1 skipped (176) | 3 min 27 s |
| HuherkoFakeSMTP E2E + MemoryLeak | `FAKESMTP_E2E_ARGS=--disableipv6 dotnet test Huherko.FakeSmtp.Tests -c Release --filter "FullyQualifiedName~E2E\|FullyQualifiedName~MemoryLeak"` | **53 passed**, 0 failed, 1 skipped (54) | 4 min 39 s |
| LumiSoft IMAP | `dotnet test imapserver/New.LumiSoft.Net.Tests` | **not run**: the project targets `netcoreapp3.1`, there is no runtime 3.1 (roll-forward also aborts the testhost). Upstream CI does not run this project either. | n/a |
| Desktop | `Huherko.FakeSmtp.Desktop.Tests` | not run (Windows only) | n/a |
| Frontend lint | `npm run lint` in `ClientApp` | **3 errors, 34 warnings** (errors: `'module' is not defined` in `jest.config.js`, `src/jest.config.js`, `src/babel.config.js`) | 2 s |
| Frontend jest | `npx jest` | **does not work**: a CommonJS configuration in a package with `"type": "module"`; there are no test files in `src/` | n/a |

E2E by class: WebUI_Routing 14, ImapFolders 9, WebUI_CheckMessageIsReceivedAndDisplayed 6, WebUI_CheckMessageBodyEncodings 4, DarkModeRendering 4, Pop3_RetrieveAnd_Delete 3, ImapAppend 3, Imap_EmptyFolder 2, the rest 1 each (SearchMessages, UrlEnvVar, UTF8, HtmlSanitization, EmlImport, Imap_OlderSearch, Imap_MessagesAvailable, MemoryLeak QuickCI).

## Known red tests (environmental, not regressions)

All of them come from the lack of IPv6 and of a second network interface in the container:

- `Rnwood.SmtpServer.Tests.ServerTests.Start_CanConnect` x3 (variants `testIpV6: True`): `SocketException: Address family not supported by protocol`.
- `Rnwood.SmtpServer.Tests.ServerTests.Start_CanNotConnect` x3 (variants `testRemoteConnection: True`): no address other than loopback (`Sequence contains no matching element`) or no IPv6, so the expected `SocketException` does not occur.
- `Huherko.FakeSmtp.Tests.MemoryLeakStressTests.MessageSearchStressTest_QuickCI_ShouldNotLeakMemory` without `--disableipv6`: the IMAP server does not start (see below), the test waits 180 s for the IMAP port and fails. With `FAKESMTP_E2E_ARGS=--disableipv6` it passes.

Skipped by upstream design: `MessageSearchStressTest_ShouldNotLeakMemory` (`Skip = "Long running test"`), `StartOnInusePort_StartupExceptionThrown` (`SkippableFact`).

## Observations for later stages

- The IMAP server has no IPv4 fallback when IPv6 is unavailable (POP3 and SMTP have one): `ImapServer.cs` adds `IPv6Any`, and `TCP_Server.StartListen` throws `SocketException (97)`, so IMAP does not come up. Workaround: `--disableipv6`. A candidate for a small upstream fix (a separate PR, not in this fork without the owner's decision). **For the fork this is now only historical:** in stage 8 IMAP detects the lack of IPv6 and starts on IPv4 (ADR-025).
- Frontend lint is not green upstream (3 errors in configuration files), yet it is listed in `AGENTS.md` as a validation step. Baseline: 3 errors / 34 warnings; our changes must not increase it.
- The `New.LumiSoft.Net.Tests` project is dead in CI (`netcoreapp3.1`).

## How to reproduce in a cloud container

```bash
apt-get install -y dotnet-sdk-10.0            # dot.net / builds.dotnet.microsoft.com are blocked
mkdir -p ~/pw-1200 && ln -s /opt/pw-browsers/chromium-1243 ~/pw-1200/chromium-1200 \
  && ln -s /opt/pw-browsers/chromium_headless_shell-1243 ~/pw-1200/chromium_headless_shell-1200
export PLAYWRIGHT_BROWSERS_PATH=~/pw-1200 FAKESMTP_E2E_ARGS=--disableipv6
```

On a machine with IPv6 and the official Chromium 1200 (`playwright.ps1 install chromium`) the expected result is 0 red tests in SmtpServer and HuherkoFakeSMTP, without workarounds.
