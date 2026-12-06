# UPSTREAM-STRATEGY: staying compatible with rnwood/smtp4dev

## Remotes and branches

| Item | Value |
|---|---|
| `upstream` | `https://github.com/rnwood/smtp4dev.git` (fetch only; **never push**) |
| `origin` | the project's own fork (to be set by the owner: `git remote add origin <fork-url>`) |
| Integration branch | `feature/multi-user-access-control` |
| Local `master` | a mirror of `upstream/master`, no commits of its own (later changed: `master` now holds the fork's code and the clean upstream is on `upstream-clean`) |
| Base point | `efbf4b29` (`3.17.0-ci20261121105-1-gefbf4b29`) |

Protection against an accidental push to upstream:
```bash
git remote set-url --push upstream DISABLED
```

## Synchronizing with upstream

Recommendation: **merge** (not rebase) `upstream/master` into the integration branch, at each milestone or for an important security fix.

```bash
git fetch upstream
git checkout master && git merge --ff-only upstream/master
git checkout feature/multi-user-access-control
git merge --no-ff upstream/master -m "chore: merge upstream master <short-sha>"
# build + component tests + full regression
```

Rebase only while the branch is not shared.

## Rules for minimizing conflicts

1. **New code in new files/directories**: `Huherko.FakeSmtp/Server/Access/`, `Server/Identity/`, `Server/Listeners/`, `Server/Audit/`, `Controllers/Admin/`, `ClientApp/src/components/admin/`, `deploy/windows/`, `docs/customization/`.
2. **In upstream files only hook points** (DI registration, a service call, the `[Authorize]` attribute), without reformatting or style clean-ups.
3. **EF migrations**: own migrations with a timestamp later than the last upstream one; name with the prefix `Custom_` (for example `20261204120000_Custom_AddAppUsers`). After an upstream merge with a new migration, regenerate only `FakeSmtpDbContextModelSnapshot.cs` (a conflict is expected, resolved by `dotnet ef migrations add` on an empty change or by a manual merge); the `DBMigrations` tests must pass.
4. **Default settings**: do not edit the upstream `appsettings.json` where a separate distribution file/profile can be used; changes of default values are described in `GAP-ANALYSIS.md`.
5. **Renamed names (ADR-045):** the projects, namespaces, service and directories have Huherko FakeSMTP names. After an upstream merge, new files must be moved to the `Huherko.FakeSmtp*` directories and their namespaces replaced according to the name map in ADR-045.
6. **SMTP library** (`smtpserver/`): changes that are generally useful (for example `LocalEndPoint` in the session) should be made so that they can go upstream as a separate, small PR, **only on the owner's explicit command**.
7. Every commit in the Conventional Commits convention (an upstream requirement).

## Candidates to report upstream (only on the owner's command)

| Change | Rationale |
|---|---|
| POP3 `PASS` verifies the password | A security bug in upstream too |
| `GET /api/server` does not return passwords | same |
| IMAP FETCH through the session's mailbox | same |
| `iframe sandbox` + CSP for HTML | A general hardening |
| `LocalEndPoint` in the SMTP library's `ISession` | Generally useful |

Note: upstream requires signing a CLA (`CLA.md`) before accepting a PR. We do not create PRs or send changes upstream without the owner's explicit command.

## License and attribution

- smtp4dev: BSD-3-Clause license (`LICENSE.md`, "Copyright (c) 2009-2018, smtp4dev project contributors"). We keep the file, the headers and the note about origin in the documentation and in the "About"/version window. Clause 3: we do not use the name "smtp4dev" or the authors' names to promote the derived product without permission, which matters for branding.
- `smtpserver/LICENSE.md`: BSD-3-Clause (Rnwood.SmtpServer project contributors).
- `imapserver/New.LumiSoft.Net/license.txt`: the LumiSoft license; keep unchanged.
- npm/NuGet dependencies: licenses unchanged; for a binary distribution include a list of licenses (third-party notices).
- The file `docs/customization/NOTICE` (to be added with branding): "A product based on smtp4dev (https://github.com/rnwood/smtp4dev), BSD-3-Clause".

## Tracking upstream changes that matter to us

At every synchronization review the changes in: `Startup.cs`, `UserValidationService.cs`, `Controllers/*`, `Data/*`, `DbModel/*`, `Migrations/*`, `Server/Imap/*`, `Server/Pop3/*`, `Server/FakeSmtpServer.cs`, `ClientApp/src/components/messageviewhtml.vue`, `settingsdialog.vue`.

```bash
git diff --stat <last-merge>..upstream/master -- Huherko.FakeSmtp/Startup.cs Huherko.FakeSmtp/Controllers Huherko.FakeSmtp/Data Huherko.FakeSmtp/DbModel Huherko.FakeSmtp/Migrations Huherko.FakeSmtp/Server
```
