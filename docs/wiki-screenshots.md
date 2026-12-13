# Wiki screenshots

The screenshots in `Huherko.FakeSmtp/ClientApp/public/wiki` are generated from the real application, not mocked.

1. Run the workflow **Wiki screenshots** (Actions, `workflow_dispatch`). It builds the app, starts a real process with
   demo data (only `*.example` addresses) and takes the pictures with Playwright
   (`Huherko.FakeSmtp.Tests/E2E/WebUI/E2ETests_WikiScreenshots.cs`, active only when `FAKESMTP_WIKI_SCREENSHOT_DIR` is set).
2. The PNG files are in the artifact `wiki-screenshots` and on the branch `claude/wiki-screenshots-out`.
3. Copy them into `Huherko.FakeSmtp/ClientApp/public/wiki`; references are in `ClientApp/src/wiki/*.md`
   (`ClientApp/tests/wiki.test.ts` checks that every referenced file exists).

Redo the screenshots after any visible UI change (theme, layout, new tabs).
