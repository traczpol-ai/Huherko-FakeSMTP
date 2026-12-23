---
title: Terminal user interface
summary: Read messages and sessions in a text window on the server.
order: 100
admin: true
keywords: tui, terminal, console, ssh, konsola, interfejs tekstowy
related: command-line, sessions
features: CLI.terminal_ui
where: command line option --tui
access: anybody who may start the program on the server
requires: an interactive terminal of at least 80 x 24 characters
status: partly-verified
statusNote: The start, the message list and F10 are tested automatically. The dialogs, compose and delete were not tested.
---
The option `--tui` shows messages and sessions in the terminal, for example over SSH.

## Step by step

1. Start the program with the option `--tui`.
2. Move with Tab and the arrow keys; the mouse works as well in most terminals.
3. Press F10 to end the program. The mail servers stop too.

## Options and defaults

| Key | Action |
| --- | --- |
| F1 | help |
| F5 | refresh; the lists also refresh every 3 seconds |
| F9 | settings |
| F10 | quit |
| Tab, arrows, Enter, Esc | move, open, close |

The tab **Messages** shows the list and, for the selected message, Message, Headers, Parts, Attachments and Raw Source, with a filter for From, To and Subject, delete and compose. The tab **Sessions** shows the SMTP conversations, with a filter for errors.

## Example

```bash
Huherko.FakeSmtp --tui --smtpport=2525 --imapport=1143
```

## Problems and fixes

| Problem | Fix |
| --- | --- |
| Nothing is shown and the program does not end | use a real terminal; without one (redirected input or output, a service, a pipeline) the program waits and has to be ended from outside |
| The picture is broken | enlarge the window and use a font with Unicode |
| Changed settings have no effect | restart the program |

## Limitations

HTML messages appear as text. Attachments, folders, rules and export are only in the panel. The fields for one global relay server and the list of SMTP users belong to the [deprecated settings](wiki:other-settings#relay).

## Security

> [!WARNING]
> The text interface asks for no account and shows all messages. Whoever can start the program with this data directory has the rights of an administrator.
