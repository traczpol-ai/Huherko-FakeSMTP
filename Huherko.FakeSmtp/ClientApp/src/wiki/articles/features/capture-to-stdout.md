---
title: Write messages to standard output
summary: Print received messages for build pipelines and stop after a number of messages.
order: 110
admin: true
keywords: stdout, delivertostdout, exitafter, ci, pipeline, standardowe wyjście, automatyczne testy
related: command-line, api-overview, mailbox-routing
features: CLI.options, CLI.capture_stdout
where: command line
access: whoever starts the program
requires: nothing
status: partly-verified
statusNote: The options are covered by unit tests; the examples were not run as a whole pipeline.
---
The program can print every received message to standard output. All log lines go to standard error, so the output contains only messages.

## Step by step

1. Start the program with `--delivertostdout=` and the names of the mailboxes, or `*` for all.
2. Add `--exitafter=` to stop after a number of messages.
3. Send the mail.
4. Read the messages from the output.

## Options and defaults

| Option | Setting | Default | Meaning |
| --- | --- | --- | --- |
| `--delivertostdout=` | `ServerOptions:DeliverToStdout` | empty = off | `*`, or names of [mailboxes](wiki:mailbox-routing) separated by commas |
| `--exitafter=` | `ServerOptions:ExitAfterMessages` | none | stop after this number of printed messages |

## Example

```bash
Huherko.FakeSmtp --smtpport=2525 --imapport="" --pop3port="" --delivertostdout="*" --exitafter=3 > messages.txt 2> server.log
```

Each message is between these lines:

```
--- BEGIN FAKESMTP MESSAGE ---
(source of the message)
--- END FAKESMTP MESSAGE ---
```

## Problems and fixes

| Problem | Fix |
| --- | --- |
| The program does not stop | fewer messages arrived than `--exitafter=` says; set a time limit in the pipeline |
| Nothing is printed | the messages went to a mailbox that is not in the list; use `*` |

## Limitations

The messages are stored in the database as well. Use `--db=""` for a database in memory.

## Security

The output contains whole messages. Take care that a public build log does not show them.
