# API browser and local wiki

## API browser (`#/api-browser`)

Open it from the **API browser** tab in the main menu (or the user menu). It lists every operation from `api/v1/swagger.json` grouped by tag, builds a form for path parameters, query parameters and a JSON body, and sends the request with your current session. Requests go only to this server. Changing requests (POST, PUT, PATCH, DELETE) need a confirmation tick. Multipart uploads are not supported. History and saved requests are stored per user in the browser; response bodies and bodies of account, password, token, login and Entra endpoints are never stored.

Under every request the browser also shows copy-ready examples for external systems (curl, PowerShell, Python requests, JavaScript fetch, C# HttpClient). They use this server's address and the `Authorization: Bearer` header with the placeholder `fakesmtp_YOUR_API_TOKEN`; the browser session is never used outside the browser, and bodies of account, password, token, login and Entra requests are left out of the examples. Create the token under **API tokens** in the user menu.

## Wiki (`#/wiki/user`, `#/wiki/admin`, `#/wiki/api`)

Both are tabs in the main tab bar next to Users and Diagnostics, visible to every signed-in user (the administrator guide only to administrators); the addresses above still work and open the matching tab.

The user guide, administrator guide (shown to administrators) and API overview are bundled with the application and work offline. Source files are in `Huherko.FakeSmtp/ClientApp/src/wiki`, screenshots in `ClientApp/public/wiki`. "?" links in dialogs open the matching section.

## Tests and limits

`cd Huherko.FakeSmtp/ClientApp && node --test tests/*.test.ts` checks the Markdown renderer's escaping and allow-lists, the URL builder, sensitive-path detection and the screenshot references; CI runs it in the `unit-tests` job. Not tested: the pages against a live backend in a browser. Screenshots use sample data.
