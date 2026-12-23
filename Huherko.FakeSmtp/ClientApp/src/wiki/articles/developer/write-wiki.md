---
title: Write for this Wiki
summary: Files, front matter, Markdown, pictures and the automatic checks.
order: 80
admin: true
keywords: wiki, markdown, article, front matter, screenshots, pisanie dokumentacji, artykuł, zrzuty ekranu
related: help-and-wiki, extend, continuous-integration
---
The articles are Markdown files in `Huherko.FakeSmtp/ClientApp/src/wiki/articles/<category>/<name>.md`. They are part of the program and are also copied to the Wiki tab on GitHub. Change only these files.

## A new article

1. Create the file. Its name becomes the address: `#/wiki/name`.
2. Start with the front matter.
3. Write the text in simple English.
4. Run the checks.

```
---
title: Mail rules
summary: One sentence for the menu and the search.
order: 80
admin: true
keywords: rules, filter, reguły poczty
related: folders, relay-rules
features: MAILRULE.apply_on_delivery
where: tab Messages, button Rules
access: everybody
requires: nothing
status: verified
---
```

| Key | Meaning |
| --- | --- |
| `title`, `summary` | necessary |
| `order` | place in the category |
| `admin` | `true`: listed for administrators only |
| `keywords` | additional words for the search, also in Polish |
| `related` | names of other articles |
| `features` | ids from `tools/qa/features.py` |
| `where`, `access`, `requires`, `status` | facts of an article about **one** function |
| `statusNote` | what is not verified and why |

An article with `where` needs the sections "Step by step", "Options and defaults", "Example", "Problems and fixes", "Limitations" and "Security".

## Markdown

| Element | Form |
| --- | --- |
| Link to an article | `[Text](wiki:name)` or `[Text](wiki:name#heading)` |
| Link to a screen | `[Text](#/api-browser)` |
| Picture | `![Description](wiki/name.png)`, file in `ClientApp/public/wiki` |
| Note | a line `> [!NOTE]`, `> [!TIP]` or `> [!WARNING]`, then `> text` |
| Headings, lists, tables, code | as usual; HTML is shown as text |

## Checks

```bash
cd Huherko.FakeSmtp/ClientApp
npm test
```

The checks fail if

- a link, heading or picture does not exist,
- a section is empty or missing,
- a setting, argument, endpoint, audit event or screen of the program is not described, or something described no longer exists,
- a JSON example is not valid or uses an unknown setting,
- a function of `features.py` has no article.

They cannot check whether a sentence is true. Try the steps in the running program.

## Pictures

The workflow **Wiki screenshots** starts the program with invented data and takes the pictures. Never use real messages. The language of the browser is English.
