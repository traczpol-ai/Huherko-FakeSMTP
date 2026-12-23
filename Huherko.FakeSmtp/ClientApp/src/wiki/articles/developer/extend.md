---
title: Extend the program
summary: What to change for a new setting, endpoint, event, table or article.
order: 50
admin: true
keywords: extend, contribute, new setting, endpoint, migration, rozszerzanie, nowa funkcja, dodawanie
related: server-components, web-client, testing, write-wiki
---
## A new setting

1. Add the property with a safe default to the class in `Server/Settings`.
2. Explain it in `appsettings.json`.
3. Add an argument in `CommandLineParser.cs` if scripts need it.
4. Add it to `ApiModel/Server.cs`, `ServerController` and `settingsdialog.vue` if it belongs in the panel.
5. Add a row to [Server settings](wiki:server-settings). Without it the Wiki tests fail.

## A new endpoint

1. Write the controller with an explicit policy: `InteractiveAdminPolicy` for the panel only, `AdminOnlyPolicy` also for tokens.
2. Read messages only through the access filter.
3. Write an audit event for a change.
4. Update `tools/qa/inventory/openapi.json`, see `docs/testing.md`.
5. Add the endpoint to the article of the [API](wiki:api-overview).

## A new audit event

Add the name to the constants in `Server/Audit` and to the table in [Audit log](wiki:audit-log#events).

## A change of the database

Add a migration for Entity Framework Core. Test the update of an existing database. A migration cannot be undone, so an older version refuses the new database.

## A new function

1. Write the tests, see [Testing](wiki:testing).
2. Add the function to `tools/qa/features.py`.
3. Write an [article](wiki:write-wiki) and name the id of the function in `features`.
4. Add a line to `CHANGELOG.md` in the section `[Unreleased]`.
5. Record an important decision as an ADR.

The title of a pull request follows Conventional Commits, for example `feat: filter messages by size`.
