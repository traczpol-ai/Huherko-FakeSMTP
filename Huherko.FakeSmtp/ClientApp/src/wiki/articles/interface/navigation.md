---
title: Menus and addresses
summary: Every entry of the user menu and the administrator menus, and the address of each page.
order: 20
keywords: menu, navigation, url, address, bookmark, nawigacja, adres, zakładka
related: screen-overview, settings-dialog, help-and-wiki
features: UI.navigation
---
## User menu

The round button with three dots in the header.

| Entry | What it does |
| --- | --- |
| API (Swagger) | opens the Swagger page of the REST API in a new tab |
| API browser | opens the [API browser](wiki:api-browser) |
| Wiki | opens this documentation |
| Help | opens the documentation of the project on GitHub (needs internet access) |
| Report a problem | opens the issue list of the project on GitHub (needs internet access) |
| About | version, licence and the origin of the program |
| Change password | [change your password](wiki:change-password) |
| Passkeys | [your passkeys](wiki:passkeys); not for administrators |
| API tokens | [your tokens](wiki:api-tokens) |
| Sign out | ends your session on the server |

![About dialog, here on the sign-in page](wiki/about.png)

## Administrator menus

Point at **Access** or **Monitoring**, or click it, and choose an entry. The name of the open page is shown next to the menu, for example *Monitoring: Audit*.

![Menu Access](wiki/menu-access.png)

![Menu Monitoring](wiki/menu-monitoring.png)

## Addresses

Every page has its own address, so you can bookmark it or send it to a colleague. The receiver has to sign in and needs the rights for the page.

| Address | Page |
| --- | --- |
| `#/messages` | Messages |
| `#/users`, `#/user-groups`, `#/object-groups` | Access |
| `#/sessions`, `#/serverlog`, `#/audit`, `#/message-reads`, `#/diagnostics` | Monitoring |
| `#/listeners`, `#/tls-certificate`, `#/entra`, `#/branding`, `#/export-access`, `#/api-tokens`, `#/passkeys`, `#/relay-rules` | Settings, opened on that tab |
| `#/wiki`, `#/wiki/<article>?section=<heading>` | Wiki |
| `#/api-browser` | API browser |
| `/setup` | [first administrator](wiki:first-start), only while there is none |
| `/api` | Swagger |
| `/api/health` | [health check](wiki:health-check), without sign-in |

If the panel is published under a path, for example with [`BasePath`](wiki:server-settings#general), the path comes before these addresses.
