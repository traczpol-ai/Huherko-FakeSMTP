# Mail clients: SMTP, IMAP and POP3

Besides the web interface, Huherko FakeSMTP speaks three mail protocols. Programs and test systems **send** mail to it over SMTP. People can **read** the mail they are allowed to see with a normal mail program over IMAP or POP3, using the same login and password as for the panel. Ports and TLS are configured by administrators ([Listeners](#/wiki/admin?section=listeners), [Settings dialog](#/wiki/admin?section=settings-dialog)).

## Which port, which address

| Protocol | Default port | Default TLS | Notes |
| --- | --- | --- | --- |
| SMTP | 25 (the installer and `--smtpport` can change it; 2525 is common for development) | none | accepts mail from anyone by default |
| IMAP | 143 | none | off in the Windows installer unless enabled; an empty IMAP port turns it off |
| POP3 | 110 | STARTTLS (not required unless the option "Require Secure Connection" is on) | off in the Windows installer unless enabled |

The host is the name or IP address of the computer running the service. Administrators may add more listeners, for example IMAP with implicit TLS on its own port (commonly 993, but any free port works); ask your administrator which ones exist (Settings > Listeners, or Diagnostics).

If your computer cannot connect from the network, the cause is usually the Windows firewall (rules exist only for the allowed network, `LocalSubnet` by default), a listener bound to `127.0.0.1`, or remote connections switched off.

## Sending mail into Huherko FakeSMTP (SMTP)

Configure the program or test system that should send mail:

| Option | Value |
| --- | --- |
| SMTP host | `localhost` on the same machine, otherwise the server name or IP |
| Port | `25` or the port your administrator chose |
| Encryption | Off / not required (default). If your program insists on TLS, an administrator must enable STARTTLS or implicit TLS on the SMTP listener (Settings, SMTP Server, or an additional listener) and install a certificate |
| Authentication | Off by default. Accepted with any credentials if your program insists, unless "Require Authentication (SMTP, IMAP, POP3)" is on |
| User name and password | empty; or, when authentication is required, an account from the Users tab (PLAIN and LOGIN) |

What happens to a message: it is stored, assigned to a mailbox, and becomes visible to users whose access rules match it (the sender, recipients, client IP or listener port). Nothing is delivered to the outside unless an administrator turned relay on and a relay rule allows it ([Relay](#/wiki/admin?section=relay)).

Quick test with PowerShell:

```
Send-MailMessage -SmtpServer localhost -Port 25 -From test@example.com -To user@example.com -Subject "Test" -Body "Hello"
```

Or with any SMTP client such as `swaks --server localhost --port 25 --to user@example.com`.

## Reading mail with IMAP

IMAP keeps messages on the server, so what you do in the mail program (read marks, folders) matches what you see in the web interface.

| Setting | Value |
| --- | --- |
| Account type | IMAP |
| Server | the host of Huherko FakeSMTP |
| Port | 143 (or the port of the IMAP listener) |
| Security | none on the default listener; "SSL/TLS" or "STARTTLS" only if an administrator created a listener with TLS (`StartTls` or `ImplicitTls`) |
| User name | your login (not an e-mail address unless your login is one) |
| Password | your panel password |

Folders you see (for a User account): Inbox, Drafts, Sent Items, Deleted Items, Junk Email, Archive and your own folders and sub-folders, with the usual special-use attributes so clients recognise them. The hierarchy separator is `/`. These are the same folders as in the web interface.

What works:

- `\Seen` and `\Flagged` flags are personal (the same as read state and importance in the web interface). Setting `\Seen` needs the permission "Can mark messages as read".
- `\Deleted` followed by EXPUNGE moves a message to Deleted Items, and from Deleted Items removes it from your own view only.
- Creating, renaming and deleting folders and copying messages work on your own folders.
- Changed access rules take effect with the next command, without reconnecting.

Administrators using IMAP see the mailbox view of the upstream program (mailbox `Default`, all folders). A disabled account sees an empty view. IMAP logins count towards the same lock-out as the web (five failures, 15 minutes).

Not verified: step-by-step behaviour of every mail program. The settings above are generic; the menus differ between Outlook, Thunderbird and others.

### Outlook (classic or new)

1. File, Add Account (or Settings, Accounts, Add account). Type any e-mail address and choose **Advanced options / Let me set up my account manually**, then **IMAP**.
2. Incoming mail: server, port 143 (or your TLS port), encryption method as agreed with your administrator, user name and password as above.
3. Outgoing mail: Outlook insists on an outgoing server. Enter the SMTP host and port of Huherko FakeSMTP, no authentication needed. Sending from Outlook into Huherko FakeSMTP works like any other SMTP client.
4. Because the default listener has no TLS, Outlook may warn; accept only on trusted networks, or ask for a TLS listener.

Outlook is not tested by this project.

### Thunderbird

1. Account Settings, Account Actions, Add Mail Account, enter a name, any e-mail address and your password, then **Configure manually**.
2. Incoming: protocol IMAP, host, port 143 (or the TLS port), SSL **None** on the default listener (or STARTTLS / SSL/TLS on a TLS listener), authentication **Normal password**, user name = your login.
3. Outgoing: the SMTP host and port, connection security none, authentication none.
4. Press Re-test, then Done. Thunderbird may ask to confirm a security exception for the self-signed certificate if TLS is used.

Thunderbird is not tested by this project.

## Reading mail with POP3

POP3 downloads the messages in your Inbox. It is meant for simple tools.

| Setting | Value |
| --- | --- |
| Server and port | the host and port 110 (or your POP3 listener) |
| Security | STARTTLS is offered on the default listener; if "Require Secure Connection" is on, sign-in without STARTTLS is refused |
| User name, password | your login and panel password |

Supported commands: `USER`, `PASS`, `STAT`, `LIST`, `UIDL`, `RETR`, `TOP`, `DELE`, `RSET`, `NOOP`, `STLS`, `CAPA`, `QUIT`. The maildrop is the state of your Inbox at sign-in. `DELE` is off unless the administrator enables POP3 deletion (`Pop3DeleteEnabled`); when enabled it removes the message from your own Inbox only. Administrators see the Inbox of the `Default` mailbox.

## Common problems

| Problem | Remedy |
| --- | --- |
| Connection refused | Wrong port, service not running, listener bound to another address, or the firewall; ask the administrator to check Listeners and Diagnostics |
| Login fails | Wrong login or password, locked account (15 minutes), account disabled, or a temporary password that was never changed in the web interface (change it there first) |
| Login works but the Inbox is empty | You have no access rules yet, or no mail matches them |
| Certificate warning | The server uses a self-signed certificate; an administrator can upload a real one (Settings > TLS certificate) |
| Program refuses unencrypted passwords | Ask for an IMAP or POP3 listener with TLS |
| Mail sent but not visible in the web interface | The message did not match your access rules, or went to another mailbox |
