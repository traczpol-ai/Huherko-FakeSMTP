# API browser and local wiki

## API browser (`#/api-browser`)

Open it from the **API browser** tab in the main menu (or the user menu). It lists every operation from `api/v1/swagger.json` grouped by tag, builds a form for path parameters, query parameters and a JSON body, and sends the request with your current session. Requests go only to this server. Changing requests (POST, PUT, PATCH, DELETE) need a confirmation tick. Multipart uploads are not supported. History and saved requests are stored per user in the browser; response bodies are never stored, and neither is the body of a request that can carry a password, token or other secret (accounts, sign-in, tokens, Entra ID, certificates, relay rules, server settings, and any body with a field that looks like a secret). Entries that an older version stored are removed when the page opens.

Under every request the browser also shows copy-ready examples for external systems (curl, PowerShell, Python requests, JavaScript fetch, C# HttpClient). They use this server's address and the `Authorization: Bearer` header with the placeholder `fakesmtp_YOUR_API_TOKEN`; the browser session is never used outside the browser, and bodies of account, password, token, login and Entra requests are left out of the examples. Create the token under **API tokens** in the user menu.

## Wiki (`#/wiki`)

The tab **Wiki** in the main tab bar is visible to every signed-in user. The wiki is part of the application, works offline and is loaded only when it is opened, so it costs nothing elsewhere in the panel and never touches the mail servers.

| Part | Where |
| --- | --- |
| Articles, one Markdown file each | `ClientApp/src/wiki/articles/<category>/<slug>.md` |
| Order and names of the categories | `ClientApp/src/wiki/catalog.ts` |
| Renderer (escapes everything, allow-list of links and pictures), search, links | `ClientApp/src/wiki/*.ts` |
| Page | `ClientApp/src/components/wiki.vue` |
| Pictures | `ClientApp/public/wiki`, see [wiki-screenshots.md](wiki-screenshots.md) |
| Facts read from the code, export, report | `ClientApp/scripts/wikiFacts.ts`, `wiki-export.ts`, `wiki-report.ts` |

Addresses are `#/wiki/<slug>?section=<heading>`. The addresses of the old wiki (`#/wiki/user`, `admin`, `clients`, `install`, `api`, `reference`, with their sections) still work and open the matching article. "?" links in the screens and dialogs open the article of that function.

### Write or change an article

The rules (front matter, sections, status) are in the wiki itself, article **Write a wiki article** (`articles/developer/write-wiki.md`). In short:

- A function article has the sections Step by step, Options and defaults, Example, Problems and fixes, Limitations and Security.
- `status` says how far the description was checked: `verified`, `partly-verified` or `not-verified`. Anything but `verified` needs a `statusNote`. Never mark something as verified that nobody tested.
- The articles are public: the same text is in the repository and in the Wiki tab on GitHub. No names, addresses or secrets of a real installation.

### Checks

`cd Huherko.FakeSmtp/ClientApp && node --test tests/*.test.ts` needs no installed packages. It fails when

- a setting, command line argument, API operation, audit event, installer property, tab or function of `tools/qa/features.py` has no article, or an article names one that does not exist,
- a default value in an article differs from the code,
- a link, anchor, picture or "?" link leads nowhere, or an article is empty or lacks a section,
- the search does not find what it should (Polish letters, upper and lower case, order of the results).

`tools/qa/tests/test_ui_wiki.py` checks the page in a browser: navigation, search, themes, narrow screens, the content policy, offline work and that SMTP keeps receiving.

`node scripts/wiki-report.ts report.md` writes the completeness report.

### GitHub Wiki

The workflow **Wiki** runs the checks for every pull request. After a change on `master` it also copies the articles to the Wiki tab of the repository. Edit the articles here, never on GitHub: the next publication replaces the pages there.

## Limits

- Multipart uploads are not supported by the API browser.
- Administrator articles are hidden from other accounts in the navigation, but they are not secret: they are part of the web files and public on GitHub.
