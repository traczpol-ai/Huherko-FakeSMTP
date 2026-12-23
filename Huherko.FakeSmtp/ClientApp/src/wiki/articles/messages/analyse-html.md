---
title: Analyse the HTML of a message
summary: Which mail programs support the HTML and CSS, and which markup errors it has.
order: 30
keywords: html, css, compatibility, validation, caniemail, outlook, gmail, analiza, zgodność, walidacja
related: read-messages, server-settings
features: UI.message_tabs
where: open message, tab Analysis
access: everybody
requires: a message with HTML
status: verified
---
## Step by step

1. Open a message and choose the tab **Analysis**. The number on the tab counts the warnings.
2. **HTML Compatibility** lists HTML and CSS features that some mail programs do not support, with the names of the programs. The link in the column **Type** leads to an explanation on the internet.
3. **HTML Validation** lists errors in the markup, with line, column and the source line.
4. Correct the template in your application and send the message again.

## Options and defaults

| Setting | Default |
| --- | --- |
| "Disable HTML validation in Analysis tab" (`ServerOptions:DisableHtmlValidation`) | off |
| "Disable HTML compatibility checks in Analysis tab" (`ServerOptions:DisableHtmlCompatibilityCheck`) | off |
| `ServerOptions:HtmlValidateConfig` | rule set `html-validate:recommended` as JSON |

## Example

A template with `display: flex` shows a compatibility warning with the programs that ignore it. A table layout for this part removes the warning.

## Problems and fixes

| Problem | Fix |
| --- | --- |
| "Message has no HTML body" | the message has only text |
| "HTML validation is disabled" | an administrator switched it off |
| The page becomes slow with a very large message | switch the checks off in Settings, **General** |

## Limitations

The list of features is part of the installed version and does not change by itself. A message without warnings can still look different in a real program.

## Security

Both checks run in your browser. The message is not sent to another service.
