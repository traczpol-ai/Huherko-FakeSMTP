---
title: Server settings
summary: Every option of ServerOptions with default, command line argument and meaning.
order: 20
admin: true
keywords: ServerOptions, options, defaults, reference, ustawienia serwera, wartości domyślne, opcje
related: other-settings, configuration-sources, command-line, settings-dialog
features: CLI.options, CONFIG.invalid_values, CONFIG.max_message_size, CONFIG.recipient_limit, CONFIG.messages_to_keep, CONFIG.sessions_to_keep, CONFIG.no_tls_by_default, CONFIG.api_rate_limit
---
All names belong to the section `ServerOptions`. **P** in the last column means that the setting is also in the [panel](wiki:settings-dialog). How to write them is in [Where settings come from](wiki:configuration-sources).

## General

| Setting | Default | Argument | Meaning | |
| --- | --- | --- | --- | --- |
| `HostName` | name of the computer | `--hostname=` | name in greetings and in the self-signed certificate | P |
| `AllowRemoteConnections` | `true` | `--allowremoteconnections` | off = mail servers listen only on this computer | P |
| `BindAddress` | empty | `--bindaddress=` | one IP address for the mail servers instead of all | P |
| `DisableIPv6` | `false` | `--disableipv6` | mail servers use IPv4 only | P |
| `LockSettings` | `false` | `--locksettings` | the panel cannot change settings | |
| `Database` | `database.db` | `--db=` | file name in the data directory; empty = memory, everything is lost at the end | |
| `RecreateDb` | `false` | `--recreatedb` | **deletes** the database at every start | |

## Web panel and API

| Setting | Default | Argument | Meaning | |
| --- | --- | --- | --- | --- |
| `Urls` | `http://127.0.0.1:5000` | `--urls=` | addresses of the panel, separated by `;`, for example `http://*:5000` | |
| `BasePath` | `/` | `--basepath=` | path behind a proxy, for example `/fakesmtp` | |
| `WebHttps` | `false` | none | HTTPS with the certificate of the server, see [HTTPS for the panel](wiki:panel-https) | |
| `WebHttpsRedirect` | `false` | none | HTTP requests are sent to HTTPS | |
| `HstsMaxAgeSeconds` | `15552000` | `--hstsmaxage=` | header on HTTPS answers; `0` = off | |
| `ContentSecurityPolicyMode` | `Enforce` | none | `Enforce`, `ReportOnly` or `Off`, see [Panel protection](wiki:panel-protection) | |
| `ApiRateLimitPerMinute` | `1200` | `--apiratelimit=` | requests of one account; `0` = no limit | |
| `ApiAnonymousRateLimitPerMinute` | `600` | `--apianonratelimit=` | requests of one address without sign-in; `0` = no limit | |
| `RequireApiTokenForExternalClients` | `true` | none | outside the panel only API tokens are accepted | |
| `CreateInitialAdministrator` | `false` | none | creates `admin` with a [one-time password](wiki:first-start#one-time-password) at the start when there is no administrator; `true` in the Docker images | |
| `WebAuthenticationRequired` | ignored | `--webauthenticationrequired` | sign-in is always required | |
| `DisableMessageSanitisation` | `false` | `--disablemessagesanitisation` | shows the original HTML to administrators. **Dangerous** | P |
| `DisableHtmlValidation` | `false` | none | no HTML validation in [Analysis](wiki:analyse-html) | P |
| `DisableHtmlCompatibilityCheck` | `false` | none | no compatibility check in Analysis | P |
| `HtmlValidateConfig` | recommended rules | `--HtmlValidateConfigfile=` | rules of the validation as JSON; the argument takes a file | |

`WebHttps` and `WebHttpsRedirect` are switched in the tab [TLS certificate](wiki:tls-certificate).

## SMTP

| Setting | Default | Argument | Meaning | |
| --- | --- | --- | --- | --- |
| `Port` | `25` | `--smtpport=` | `0` = chosen automatically | P |
| `MaxMessageSize` | `52428800` | `--maxmessagesize=` | bytes; `0` = no limit; in the panel in MB | P |
| `MaxConnections` | `100` | `--maxconnections=` | for each listener, also IMAP and POP3; `0` = no limit | |
| `MaxConnectionsPerClient` | `25` | `--maxconnectionsperclient=` | SMTP connections from one address; `0` = no limit | |
| `MaxRecipientsPerMessage` | `100` | `--maxrecipients=` | `0` = no limit | |
| `ValidateBareLineFeed` | `false` | none | refuses messages with single line feeds | |
| `SmtpAllowAnyCredentials` | `true` | `--smtpallowanycredentials` | every login is accepted, see [SMTP authentication](wiki:smtp-authentication) | P |
| `AuthenticationRequired` | `false` | `--authenticationrequired` | clients have to sign in before they send | P |
| `SmtpEnabledAuthTypesWhenNotSecureConnection` | `PLAIN,LOGIN,CRAM-MD5,XOAUTH2` | `--SmtpAuthTypesNotSecure=` | methods without TLS | P |
| `SmtpEnabledAuthTypesWhenSecureConnection` | `PLAIN,LOGIN,CRAM-MD5,XOAUTH2` | `--SmtpAuthTypesSecure=` | methods with TLS | P |
| `OAuth2Authority` | empty | `--oauth2authority=` | address of the identity provider | P |
| `OAuth2Audience` | empty | `--oauth2audience=` | expected audience | P |
| `OAuth2Issuer` | empty | `--oauth2issuer=` | expected issuer; empty = from the provider | P |
| `CredentialsValidationExpression` | empty | none | [expression](wiki:smtp-expressions) | P |
| `RecipientValidationExpression` | empty | none | expression | P |
| `MessageValidationExpression` | empty | none | expression | P |
| `CommandValidationExpression` | empty | none | expression | P |
| `NumberOfSessionsToKeep` | `100` | `--sessionstokeep=` | see [SMTP sessions](wiki:sessions) | P |
| `Users` | empty | `--user=` | **deprecated**, see [Users](wiki:users#import-old-smtp-users) | |

## IMAP and POP3

| Setting | Default | Argument | Meaning | |
| --- | --- | --- | --- | --- |
| `ImapPort` | `143` | `--imapport=` | empty = off | P |
| `ImapTlsMode` | `StartTls` | `--imaptlsmode=` | `None`, `StartTls`, `ImplicitTls` | P |
| `ImapSecureConnectionRequired` | `true` | `--imapsecureconnectionrequired` | no password without TLS on a listener with TLS | P |
| `ImapAllowAnonymous` | `false` | `--imapallowanonymous` | unknown logins read the default mailbox. Only for tests | |
| `Pop3Port` | `110` | `--pop3port=` | empty = off | P |
| `Pop3TlsMode` | `StartTls` | `--pop3tlsmode=` | as for IMAP | P |
| `Pop3SecureConnectionRequired` | `true` | `--pop3secureconnectionrequired` | as for IMAP | P |
| `Pop3AllowAnonymous` | `false` | `--pop3allowanonymous` | as for IMAP | |
| `Pop3DeleteEnabled` | `false` | `--pop3deleteenabled` | allows `DELE` with the permission to delete | |

## TLS

| Setting | Default | Argument | Meaning | |
| --- | --- | --- | --- | --- |
| `TlsMode` | `None` | `--tlsmode=` | mode of the default SMTP listener, see [TLS for mail servers](wiki:mail-tls) | P |
| `SecureConnectionRequired` | `false` | `--secureconnectionrequired` | SMTP clients have to use TLS | P |
| `TlsCertificate` | empty | `--tlscertificate=` | file `.pfx`, `.crt` or `.cer`; empty = self-signed | |
| `TlsCertificatePrivateKey` | empty | `--tlscertificateprivatekey=` | PEM file with the key, if it is separate | |
| `TlsCertificatePassword` | empty | `--tlscertificatepassword=` | password of the file; better as an environment variable | |
| `TlsCertificateStoreThumbprint` | empty | `--tlscertificatestorethumbprint=` | certificate of the Windows store | |
| `TlsManagedCertificate` | empty | none | set by the panel after an upload; do not edit it | |
| `SslProtocols` | empty | `--sslprotocols=` | for example `Tls12,Tls13`; empty = operating system | |
| `TlsCipherSuites` | empty | `--tlsciphersuites=` | not on Windows | |

## Mailboxes

| Setting | Default | Argument | Meaning | |
| --- | --- | --- | --- | --- |
| `Mailboxes` | empty | `--mailbox=` | see [Mailbox routing](wiki:mailbox-routing) | P |
| `DeliverMessagesToUsersDefaultMailbox` | `true` | `--delivermessagestousersdefaultmailbox` | mail of a signed-in client goes to the mailbox of this account | P |

## Retention and export

| Setting | Default | Argument | Meaning | |
| --- | --- | --- | --- | --- |
| `NumberOfMessagesToKeep` | `0` | `--messagestokeep=` | for each mailbox; `0` = no limit | P |
| `MessageRetentionDays` | `0` | `--messageretentiondays=` | up to 3650; `0` = forever | P |
| `MessageRetentionMaxStorageMb` | `0` | none | `0` = no limit | P |
| `MessageRetentionOverflowAction` | `WarnOnly` | none | or `DeleteOldest` | P |
| `AuditRetentionDays` | `365` | `--auditretentiondays=` | `0` or 30 to 3650 | P |
| `RetentionCheckIntervalMinutes` | `60` | none | 1 to 1440 | |
| `ExportRetentionHours` | `24` | none | life of an export file | |
| `ExportMaxMessages` | `100000` | none | messages in one export | |
| `ExportMaxConcurrentJobs` | `2` | none | exports at the same time | |

Details: [Retention](wiki:retention), [Export messages](wiki:export-messages).

## Log files

| Setting | Default | Argument | Meaning | |
| --- | --- | --- | --- | --- |
| `FileLogEnabled` | `false` | `--filelog` | see [Log files](wiki:log-files) | P |
| `FileLogFormat` | `Json` | `--filelogformat=` | `Json`, `Ecs`, `Gelf`, `Cef`, `Leef` | P |
| `FileLogDirectory` | `logs` | `--filelogdirectory=` | in the data directory | |
| `FileLogRetentionDays` | `30` | `--filelogretentiondays=` | 1 to 3650 | P |
| `FileLogMaxFileSizeMb` | `50` | `--filelogmaxfilesize=` | 1 to 1024 | P |
| `FileLogMaxTotalSizeMb` | `1024` | `--filelogmaxtotalsize=` | the oldest files are deleted first | P |

## Output for scripts

| Setting | Default | Argument | Meaning | |
| --- | --- | --- | --- | --- |
| `DeliverToStdout` | empty | `--delivertostdout=` | mailboxes or `*`, see [Capture to standard output](wiki:capture-to-stdout) | |
| `ExitAfterMessages` | empty | `--exitafter=` | ends the program after this number of messages | |
