---
title: Troubleshooting
summary: Step-by-step help for the most frequent problems.
order: 80
keywords: problem, help, does not work, cannot connect, no messages, nie działa, brak wiadomości, rozwiązywanie problemów, awaria
related: diagnostics-screen, server-log, sessions, error-messages, faq
---
## A message does not arrive

1. Open Monitoring, [Sessions](wiki:sessions). Is there a session at the time of the test?
2. **No session:** the application does not reach the server. Check name and port in the application, then test from that computer: `Test-NetConnection SERVER -Port 25` or `nc -vz SERVER 25`.
3. **Session with an error:** the last answer in the session names the reason, see [Error messages](wiki:error-messages#smtp-answers).
4. **Session without an error:** the message is stored. Look as an administrator in all mailboxes and folders.
5. The administrator sees it, but the user does not: check the [access rules](wiki:access-rules#preview) and the mail rules of the user.
6. It was there and disappeared: look for `message.` events in the [audit log](wiki:audit-log).

## The panel does not open

1. Is the program running? `Get-Service HuherkoFakeSMTP`, `docker ps` or the output of the program.
2. Try the address on the server itself: `http://127.0.0.1:5000`.
3. It works there but not from another computer: by default the panel listens only locally. Set [`Urls`](wiki:server-settings#web-panel-and-api), preferably with [HTTPS](wiki:panel-https), and allow the port in the firewall.
4. After a change to HTTPS: use `https://` and the right port, or switch the redirect off in the settings file.
5. The page stays empty: reload it with Ctrl+F5.

## Nobody can sign in

1. Wait 5 minutes after wrong passwords.
2. Another administrator can press **Unlock** or **Reset password**.
3. Without an administrator: [`--reset-admin-password`](wiki:command-line#commands) on the server, with the right data directory.
4. A strange "Create administrator" page appears: the program uses another, empty [data directory](wiki:data-directory).

## The service does not start

1. Read the Windows event log, Application, source `HuherkoFakeSMTP`, or the output of the container.
2. Usual reasons: a port is in use, the settings file is not valid JSON, no rights on the data directory, the database is from a newer version.
3. Start the program by hand in a console with the same data directory. The message is then on the screen.

## A mail program cannot connect

1. IMAP and POP3 are switched off in the Windows installer unless you chose them. Check [Diagnostics](wiki:diagnostics-screen).
2. Compare port and encryption with [Set up a mail program](wiki:mail-clients).
3. Change a temporary password in the panel first.

## Relay does not send

1. The header shows whether relay is on.
2. Use **Test rules** in the [relay rules](wiki:relay-rules) with the sender and the recipient.
3. Search in the [server log](wiki:server-log) for the recipient.

## It became slow

1. Look at the number of messages in Diagnostics and set a [retention](wiki:retention).
2. Avoid searches in very large folders.
3. Check disk space and memory of the server.

## Report a problem

Write down the version (user menu, **About**), the time, what you did and what happened. Add the [anonymised diagnostics](wiki:diagnostics-export). Do not send the data directory.
