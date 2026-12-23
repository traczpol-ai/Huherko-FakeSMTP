---
title: Validation expressions
summary: JavaScript expressions that accept, refuse, delay or slow down SMTP clients.
order: 50
admin: true
keywords: javascript, expression, validation, error code, delay, throttle, reject, simulate, wyrażenia, symulacja błędów, odrzucanie, opóźnienie
related: smtp-server, smtp-authentication, sessions, error-messages
features: SMTP.validation_expressions, UI.expression_editor
where: Settings, SMTP Server
access: Administrator
requires: basic knowledge of JavaScript
status: verified
---
Use expressions to test how your application reacts when a mail server refuses mail or is slow.

## Step by step

1. Open Settings, **SMTP Server** and find one of the four expression fields.
2. Type the expression, or open the editor next to the field. It lists variables and functions and checks the syntax.
3. Press **Save**. The expression works for the next message.
4. Send a test message and look at the answer in [SMTP sessions](wiki:sessions).
5. Empty the field to switch the expression off.

## Options and defaults

All fields are empty by default: everything is accepted.

| Field | Setting | Runs | Variables |
| --- | --- | --- | --- |
| Credentials | `ServerOptions:CredentialsValidationExpression` | at `AUTH`; decides alone | `credentials`, `session` |
| Recipient | `ServerOptions:RecipientValidationExpression` | for every `RCPT TO` | `recipient`, `session` |
| Message | `ServerOptions:MessageValidationExpression` | after the content | `message`, `session` |
| Command | `ServerOptions:CommandValidationExpression` | for every command | `command`, `session` |

### Result

| Result | Credentials, recipient | Message, command |
| --- | --- | --- |
| `true` | accepted | accepted |
| `false` | refused | refused with `554` |
| `null` or nothing | refused: return `true` | accepted |
| number | refused | refused with this code |
| text | refused | refused with `554` and this text |

### Functions

| Function | Effect |
| --- | --- |
| `error(code, text)` | answers with this code and text |
| `delay(seconds)` | waits and returns `true`; `-1` waits practically forever |
| `random(min, max)` | whole number from min up to max - 1 |
| `throttle(bps)` | limits the connection to this number of bits per second and returns `true` |
| `disconnect()` | closes the connection at once |

### Variables

| Variable | Properties |
| --- | --- |
| `session` | `id`, `startDate`, `clientAddress`, `clientName`, `error`, `errorType` |
| `credentials` | `Type`, `username`, `password` |
| `recipient` | text with the address |
| `message` | `id`, `from`, `to`, `cc`, `bcc`, `deliveredTo`, `subject`, `receivedDate`, `secureConnection`, `hasHtmlBody`, `hasPlainTextBody`, `headers`, `parts`, `mimeParseError` |
| `command` | `Verb`, `ArgumentsText`, `Text`, `IsValid`, `IsEmpty` |

## Example

| Goal | Field | Expression |
| --- | --- | --- |
| Refuse one recipient | Recipient | `recipient != "blocked@example.com"` |
| Temporary error for one recipient | Recipient | `recipient == "busy@example.com" ? error(450, "Mailbox busy") : true` |
| Refuse by subject | Message | `message.subject.includes("spam") ? error(554, "Refused as spam") : null` |
| One message in five fails | Message | `random(0, 5) == 0 ? 451 : null` |
| Slow server | Command | `command.Verb == "DATA" ? delay(10) : null` |
| Slow line | Command | `command.Verb == "EHLO" ? throttle(9600) : null` |
| Broken connection | Command | `command.Verb == "RCPT" ? disconnect() : null` |
| Accept one login only | Credentials | `credentials.username == "app" && credentials.password == "secret"` |

## Problems and fixes

| Problem | Fix |
| --- | --- |
| Every message is refused with "MessageValidationExpression failed" | the expression has an error at run time; the [server log](wiki:server-log) shows it |
| The expression has no effect | it has a syntax error and is ignored; search for "Error parsing" in the server log |
| Every recipient is refused | the expression has to return `true` for the others |

## Limitations

- Expressions cannot open files or network connections and keep no values between two calls.
- An expression with `delay` holds its connection and counts for the connection limits.

## Security

Only administrators can read and change expressions. Do not write real passwords into them: they are stored in readable form in the settings file. A change is recorded in the [audit log](wiki:audit-log).
