# Instance branding (name and logo)

An administrator can give the instance its own name and logo after installation, in the **Branding** tab of the main menu.

![Branding tab](../Huherko.FakeSmtp/ClientApp/public/wiki/branding.png)

## What changes

- **Instance name** (1 to 60 characters, no control characters, no `<` or `>`): replaces "Huherko FakeSMTP" in the header (when no logo is set), the sign-in page, the browser tab title, desktop notifications and the About window. An empty name means the default.
- **Logo** (PNG, JPEG or SVG, at most 512 KB): replaces the default logo in the header and on the sign-in page. Without a logo but with a custom name, the name is shown as text.
- **Restore default branding** removes both.
- The smtp4dev attribution, the licence text and the version information are not part of the branding and always stay visible (About window, sign-in page footer).

![Sign-in page](../Huherko.FakeSmtp/ClientApp/public/wiki/branding-login.png)

## Where it is stored

In the data directory next to the editable `appsettings.json`: `branding/branding.json` and `branding/logo.png|jpg|svg`. On Windows installed from the MSI this is `C:\ProgramData\HuherkoFakeSMTP\branding`, outside the program folder, so updates keep it. If the instance keeps its settings read-only (no writable data directory), the tab is shown read-only and changes are refused with `409`.

## Logo checks

The file type is decided by its **content**, not by its name or `Content-Type`. PNG must have a valid header and at most 4096 pixels per side. SVG is parsed with DTDs disabled and then cleaned: only plain vector elements are kept (`svg`, `g`, `path`, shapes, `text`, `defs`, gradients, `clipPath`, `mask`, `use`, `symbol`, `title`, `desc`); `script`, `style`, `foreignObject`, `image`, `a`, animations and anything else are removed, as are event attributes, `href` values other than `#id`, `url()` other than `#id`, `javascript:` and `data:` values. The logo is served with `X-Content-Type-Options: nosniff` and a restrictive `Content-Security-Policy`.

## API

| Request | Who | Purpose |
|---|---|---|
| `GET api/branding` | anyone (the sign-in page needs it) | public name, `hasLogo`, `logoUrl` |
| `GET api/branding/logo` | anyone | the logo image (404 when the default is used) |
| `GET api/admin/branding` | administrator, browser session | full view including `canEdit` and `maxLogoBytes` |
| `PUT api/admin/branding/name` | administrator, browser session | body `{"instanceName": "..."}` |
| `POST api/admin/branding/logo` | administrator, browser session | multipart field `file` |
| `DELETE api/admin/branding/logo` | administrator, browser session | remove the logo |
| `DELETE api/admin/branding` | administrator, browser session | restore the default branding |

API tokens cannot change branding. Changes are written to the audit log (`settings.branding.name_changed`, `.logo_set` with size and SHA-256 but not the image, `.logo_removed`, `.reset`).
