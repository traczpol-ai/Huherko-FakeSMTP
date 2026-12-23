---
title: Use this Wiki
summary: Search, menu, links from the program and addresses of articles.
order: 50
keywords: help, search, documentation, pomoc, wyszukiwanie, dokumentacja
related: screen-overview, write-wiki, api-browser
features: UI.api_browser_wiki, UI.wiki_search, UI.wiki_navigation, UI.wiki_responsive, UI.wiki_offline
---
The Wiki is part of the program. It works without internet access, uses the theme of the panel and shows the documentation of exactly the installed version.

![An article with the side menu and the table of contents](wiki/wiki.png)

## Find an article

- **Search** at the top of the side menu looks through titles, headings, settings, error messages and the text. Upper and lower case and diacritics make no difference: `Zurich` finds the same as `zürich`. Many Polish words work as well, with or without their special letters. Small typing errors are corrected.
- Use the arrow keys and Enter to choose a result and Escape to clear the field.
- The **side menu** lists all articles by category. On a narrow screen it opens with **Contents**.
- The **start page** (`#/wiki`) shows all categories.

## In an article

| Element | Meaning |
| --- | --- |
| Path at the top | category and title; leads back to the category |
| Facts below the title | where the function is, who may use it and whether it is tested |
| **On this page** | the headings of the article |
| `#` next to a heading | link to this heading |
| **Copy** | copies a code example |
| Related articles, Previous, Next | further reading |

## Links from the program

A small **?** next to a title in the program opens the matching article in a new tab, so your work stays open.

## Articles for administrators

They are listed only for administrators. The texts contain no secrets; the same documentation is public on GitHub. The rights to a function are always checked by the server, not by the Wiki.

## Status of a function

| Status | Meaning |
| --- | --- |
| Verified | covered by automated tests or checked in the running program |
| Partly verified | the article says which part is not checked |
| Not verified | implemented, but nobody checked it in a real environment |
| Deprecated | kept for old installations; do not use it for new ones |
