# Wiki screenshots

The pictures in `Huherko.FakeSmtp/ClientApp/public/wiki` show the real application, started with invented data (only `*.example` addresses). `Huherko.FakeSmtp.Tests/E2E/WebUI/E2ETests_WikiScreenshots.cs` takes them; it runs only when `FAKESMTP_WIKI_SCREENSHOT_DIR` is set.

## In GitHub Actions

1. Start the workflow **Wiki screenshots** by hand and enter the version that the header should show.
2. The PNG files are in the artifact `wiki-screenshots` and on the branch `claude/wiki-screenshots-out`.
3. Copy them to `Huherko.FakeSmtp/ClientApp/public/wiki`, and reduce them to 256 colours to keep the program small.

## On your computer

```bash
dotnet build Huherko.FakeSmtp.Tests -c Release -p:VersionPrefix=1.1.0 -p:IncludeSourceRevisionInInformationalVersion=false
pwsh Huherko.FakeSmtp.Tests/bin/Release/net11.0/playwright.ps1 install chromium
FAKESMTP_WIKI_SCREENSHOT_DIR=/tmp/wiki dotnet test Huherko.FakeSmtp.Tests -c Release --no-build --filter "FullyQualifiedName~E2ETests_WikiScreenshots"
```

## Rules

- English only: the browser runs in English, the data has English names, and the generator refuses a picture of a page that contains Polish letters.
- Take the pictures again after a visible change of the panel (theme, layout, new tab).
- `tests/wiki.test.ts` fails when an article names a picture that does not exist, or when a picture is not used.
- There are no pictures of the installer, because its windows can only be taken on Windows.
