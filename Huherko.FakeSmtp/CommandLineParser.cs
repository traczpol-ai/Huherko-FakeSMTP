using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Security.Authentication;
using CommandLiners;
using Mono.Options;

namespace Huherko.FakeSmtp
{
    public static class CommandLineParser
    {
        public static MapOptions<CommandLineOptions> TryParseCommandLine(IEnumerable<string> args, bool isDesktopApp)
        {
            MapOptions<CommandLineOptions> map = new MapOptions<CommandLineOptions>();
            StringWriter errorStream = new StringWriter();

            bool help = false;
            bool hadBadArgs = false;
            
            // Check if delivertostdout is enabled - if so, help hint goes to stderr to keep stdout clean for message content
            // Etap 12: --deployment-info wypisuje JSON na stdout, więc podpowiedź idzie wtedy na stderr.
            bool deliverToStdout = args.Any(a => a.StartsWith("--delivertostdout", StringComparison.OrdinalIgnoreCase)
                                                 || a.Equals("--deployment-info", StringComparison.OrdinalIgnoreCase));

            OptionSet options = new OptionSet
            {
                { "h|help|?", "Shows this message and exits", _ =>  help = true},
                { "baseappdatapath=","Set the base config and appData path", data => map.Add(data, x => x.BaseAppDataPath)},
                { "hostname=", "Specifies the server hostname. Used in auto-generated TLS certificate for SMTP if enabled.", data => map.Add(data, x => x.ServerOptions.HostName) },
                { "allowremoteconnections", "Specifies if remote connections will be allowed to the SMTP and IMAP servers. Use -allowremoteconnections+ to enable or -allowremoteconnections- to disable", data => map.Add((data !=null).ToString(), x => x.ServerOptions.AllowRemoteConnections) },
                { "bindaddress=", "Specifies the IP address to bind to for SMTP and IMAP servers. If not specified, the behavior is determined by allowremoteconnections", data => map.Add(data, x => x.ServerOptions.BindAddress) },
                { "disableipv6", "If true, SMTP and IMAP servers will NOT listen using IPv6 Dual Stack", data => map.Add((data !=null).ToString(), x => x.ServerOptions.DisableIPv6)},
                { "smtpport=", "Set the port the SMTP server listens on. Specify 0 to assign automatically", data => map.Add(data, x => x.ServerOptions.Port) },
                { "db=", "Specifies the path where the database will be stored relative to APPDATA env var on Windows or XDG_CONFIG_HOME on non-Windows. Specify \"\" to use an in memory database.", data => map.Add(data, x => x.ServerOptions.Database) },
                { "messagestokeep=", "Specifies the number of messages to keep per mailbox (0 = no limit)", data => map.Add(data, x => x.ServerOptions.NumberOfMessagesToKeep) },
                { "sessionstokeep=", "Specifies the number of sessions to keep", data => map.Add(data, x => x.ServerOptions.NumberOfSessionsToKeep) },
                { "tlsmode=", "Specifies the TLS mode to use for SMTP only. (POP3 uses --pop3tlsmode). Valid options: None, StartTls, ImplicitTls.", data => map.Add(data, x => x.ServerOptions.TlsMode) },
                { "tlscertificatestorethumbprint=", "Specifies the thumbprint to find the certificate from the computer's store to use for SMTP if TLS is enabled/requested. This must be an X509. Specify \"\" to use the path option, or an auto-generated self-signed certificate (then see console output on first startup).", data => map.Add(data, x => x.ServerOptions.TlsCertificateStoreThumbprint) },
                { "tlscertificate=", "Specifies the TLS certificate file to use for SMTP if TLS is enabled/requested. This must be an X509 certificate - generally a .CER, .CRT or .PFX file. If using .CER or .CRT, you must provide the private key separately using --tlscertificateprivatekey.  Specify \"\" to use an auto-generated self-signed certificate (then see console output on first startup).", data => map.Add(data, x => x.ServerOptions.TlsCertificate) },
                { "tlscertificateprivatekey=", "Specifies the corresponding private key file for the SMTP TLS certificate if the private key is not part of the TlsCertificate file", data => map.Add(data, x => x.ServerOptions.TlsCertificatePrivateKey) },
                { "tlscertificatepassword=", "Specifies the password for  SMTP TLSCertificate/TlsCertificatePrivateKey", data => map.Add(data, x => x.ServerOptions.TlsCertificatePassword) },
                { "relaysmtpserver=", "Sets the name of the SMTP server that will be used to relay messages or \"\" if messages relay should not be allowed", data => map.Add(data, x => x.RelayOptions.SmtpServer) },
                { "relayenabled", "Allows external relay and delivery (auto-relay, Relay, Reply, Compose). Off by default: without it no message leaves Huherko FakeSMTP even when a relay SMTP server is set.", data => map.Add((data != null).ToString(), x => x.RelayOptions.Enabled) },
                { "relaysmtpport=", "Sets the port number for the SMTP server used to relay messages", data => map.Add(data, x => x.RelayOptions.SmtpPort) },
                { "relayautomaticallyemails=", "OBSOLETE, ignored (ADR-048): automatic relay is controlled only by relay rules defined by an administrator in the web UI (Relay rules tab)", data => map.Add(data, x => x.RelayOptions.AutomaticEmailsString) },
                { "relaysenderaddress=", "Specifies the address used in MAIL FROM when relaying messages. (Sender address in message headers is left unmodified). The sender of each message is used if not specified.", data => map.Add(data, x => x.RelayOptions.SenderAddress) },
                { "relayusername=", "The username for the SMTP server used to relay messages. If \"\" no authentication is attempted", data => map.Add(data, x => x.RelayOptions.Login) },
                { "relaypassword=", "The password for the SMTP server used to relay messages", data => map.Add(data, x => x.RelayOptions.Password) },
                { "relaytlsmode=",  "Sets the TLS mode when connecting to relay SMTP server. See: http://www.mimekit.net/docs/html/T_MailKit_Security_SecureSocketOptions.htm", data => map.Add(data, x => x.RelayOptions.TlsMode) },
                { "imapport=", "Specifies the port the IMAP server will listen on - allows standard email clients to view/retrieve messages. Specify --imapport=\"\" to disable the IMAP server.", data => map.Add(data, x => x.ServerOptions.ImapPort) },
                { "pop3port=", "Specifies the port the POP3 server will listen on - allows standard email clients to retrieve messages. Specify --pop3port=\"\" to disable the POP3 server.", data => map.Add(data, x => x.ServerOptions.Pop3Port) },
                { "imaptlsmode=", "Specifies the TLS mode for IMAP (None|StartTls|ImplicitTls).", data => map.Add(data, x => x.ServerOptions.ImapTlsMode) },
                { "pop3tlsmode=", "Specifies the TLS mode for POP3 (None|StartTls|ImplicitTls).", data => map.Add(data, x => x.ServerOptions.Pop3TlsMode) },
                { "imapsecureconnectionrequired", "Require secure connection (TLS) for IMAP clients: LOGIN and AUTHENTICATE are refused until STARTTLS or implicit TLS", data => map.Add((data != null).ToString(), x => x.ServerOptions.ImapSecureConnectionRequired) },
                { "pop3secureconnectionrequired", "Require secure connection (TLS) for POP3 clients", data => map.Add((data != null).ToString(), x => x.ServerOptions.Pop3SecureConnectionRequired) },
                { "nousersettings", "Skip loading of appsetttings.json file in %APPDATA%", data => map.Add((data != null).ToString(), x => x.NoUserSettings) },
                { "debugsettings", "Prints out most settings values on startup", data => map.Add((data != null).ToString(), x => x.DebugSettings) },
                { "recreatedb", "Recreates the DB on startup if it already exists", data => map.Add((data != null).ToString(), x => x.ServerOptions.RecreateDb) },
                { "locksettings", "Locks settings from being changed by user via web interface", data => map.Add((data != null).ToString(), x => x.ServerOptions.LockSettings) },
                { "installpath=", "Sets path to folder containing wwwroot and other files", data => map.Add(data, x => x.InstallPath) },
                { "disablemessagesanitisation", "Disables message HTML sanitisation.", data => map.Add((data != null).ToString(), x => x.ServerOptions.DisableMessageSanitisation) },
                { "applicationName=","",  data => map.Add(data, x => x.ApplicationName), true},
                { "imapallowanonymous", "Allows anonymous IMAP logins (any login that is not a Huherko FakeSMTP account) with read-only access to the default mailbox. Off by default.", data => map.Add((data != null).ToString(), x => x.ServerOptions.ImapAllowAnonymous) },
                { "pop3allowanonymous", "Allows anonymous POP3 logins (any login that is not a Huherko FakeSMTP account) with read-only access to the default mailbox. Off by default.", data => map.Add((data != null).ToString(), x => x.ServerOptions.Pop3AllowAnonymous) },
                { "pop3deleteenabled", "Allows POP3 DELE. Administrators and users with the delete permission can then delete messages in their scope. Off by default.", data => map.Add((data != null).ToString(), x => x.ServerOptions.Pop3DeleteEnabled) },
                { "authenticationrequired", "Requires that SMTP clients authenticate (IMAP always requires a Huherko FakeSMTP account)", data => map.Add((data != null).ToString(), x => x.ServerOptions.AuthenticationRequired) },
                { "secureconnectionrequired", "Requires that SMTP clients use SSL/TLS", data => map.Add((data != null).ToString(), x => x.ServerOptions.SecureConnectionRequired) },
                { "smtpallowanycredentials", "True if the SMTP server will allow any credentials to be used without checking them again the 'Users'", data => map.Add((data != null).ToString(), x => x.ServerOptions.SmtpAllowAnyCredentials) },
                { "webauthenticationrequired", "Require authentication for web interface", data => map.Add((data != null).ToString(), x => x.ServerOptions.WebAuthenticationRequired) },
                { "delivermessagestousersdefaultmailbox", "True if the mailbox recipient filter should be ignored for authenticated smtp sessions and messages should be delivered to the user's default mailbox instead", data => map.Add((data != null).ToString(), x => x.ServerOptions.DeliverMessagesToUsersDefaultMailbox) },
                { "user=", "Adds a user and password combination for web, SMTP and IMAP. Use format username=password. This option can be repeated to add multiple users.", data =>
                       map.Add(data, x => x.ServerOptions.Users)},
                { "SmtpAuthTypesNotSecure=", "SMTP auth type enabled when not using secure connection (choices: ANONYMOUS, PLAIN, LOGIN, CRAM-MD5). Separate values with comma.", data =>
                       map.Add(data, x => x.ServerOptions.SmtpEnabledAuthTypesWhenNotSecureConnection) },
                { "SmtpAuthTypesSecure=", "SMTP auth type enabled when  using secure connection (choices: ANONYMOUS, PLAIN, LOGIN, CRAM-MD5). Separate values with comma.", data =>
                       map.Add(data, x => x.ServerOptions.SmtpEnabledAuthTypesWhenSecureConnection) },
                { "mailbox=", "Adds a mailbox in Name=Recipients format or as JSON. See appsettings.json for JSON format with header/source filters. This option can be repeated to add multiple mailboxes.", data =>
                       map.Add(data, x => x.ServerOptions.Mailboxes)},
                { "sslprotocols=", "Specifies the SSL/TLS protocol version(s) that will be allowed. Separate with commas. See https://learn.microsoft.com/en-us/dotnet/api/system.security.authentication.sslprotocols?view=net-9.0", data => map.Add(data, x => x.ServerOptions.SslProtocols)  },
                { "tlsciphersuites=", "Specifies the TLS cipher suites to be allowed. Not supported on Windows. Separate with commas. See https://learn.microsoft.com/en-us/dotnet/api/system.net.security.tlsciphersuite?view=net-9.0", data => map.Add(data, x => x.ServerOptions.TlsCipherSuites) },
                { "HtmlValidateConfigfile=", "Defines path to a config file used for HTML validation. See https://html-validate.org/usage/index.html#configuration", data => map.Add(File.ReadAllText(data), x => x.ServerOptions.HtmlValidateConfig) },
                { "messageretentiondays=", "Deletes messages older than this number of days (0 = keep forever)", data => map.Add(data, x => x.ServerOptions.MessageRetentionDays) },
                { "auditretentiondays=", "Deletes audit log entries older than this number of days (0 = keep forever, otherwise at least 30)", data => map.Add(data, x => x.ServerOptions.AuditRetentionDays) },
                { "filelog", "Write every log (server, audit, message reads, SMTP sessions, CSP violations) also to files for a log collector", data => map.Add((data != null).ToString(), x => x.ServerOptions.FileLogEnabled) },
                { "filelogformat=", "Format of the log files: Json (default; Wazuh, Splunk, Loki, Sentinel), Ecs (Elastic, OpenSearch), Gelf (Graylog), Cef or Leef (QRadar)", data => map.Add(data, x => x.ServerOptions.FileLogFormat) },
                { "filelogdirectory=", "Folder of the log files (default: logs in the data directory)", data => map.Add(data, x => x.ServerOptions.FileLogDirectory) },
                { "filelogretentiondays=", "Deletes archived log files older than this number of days (1-3650, default 30)", data => map.Add(data, x => x.ServerOptions.FileLogRetentionDays) },
                { "filelogmaxfilesize=", "Size of one log file in MB before it moves to the archive (1-1024, default 50)", data => map.Add(data, x => x.ServerOptions.FileLogMaxFileSizeMb) },
                { "filelogmaxtotalsize=", "Disk space of all log files in MB (default 1024)", data => map.Add(data, x => x.ServerOptions.FileLogMaxTotalSizeMb) },
                { "maxmessagesize=", "Defines the maximum message size in bytes accepted by the SMTP server", data => map.Add(data, x => x.ServerOptions.MaxMessageSize) },
                { "maxconnectionsperclient=", "Maximum concurrent SMTP connections from one client address (0 = no limit, default 25)", data => map.Add(data, x => x.ServerOptions.MaxConnectionsPerClient) },
                { "maxconnections=", "Maximum concurrent SMTP connections per listener (0 = no limit, default 100)", data => map.Add(data, x => x.ServerOptions.MaxConnections) },
                { "apiratelimit=", "API requests per minute and signed-in account (0 = no limit, default 1200)", data => map.Add(data, x => x.ServerOptions.ApiRateLimitPerMinute) },
                { "apianonratelimit=", "API requests per minute and client address without an identity, e.g. sign-in (0 = no limit, default 600)", data => map.Add(data, x => x.ServerOptions.ApiAnonymousRateLimitPerMinute) },
                { "maxrecipients=", "Maximum recipients per message (0 = no limit, default 100)", data => map.Add(data, x => x.ServerOptions.MaxRecipientsPerMessage) },
                { "hstsmaxage=", "max-age in seconds of the Strict-Transport-Security header sent on HTTPS requests (0 = off, default 15552000 = 180 days)", data => map.Add(data, x => x.ServerOptions.HstsMaxAgeSeconds) },
                { "tui", "Run with Terminal User Interface (TUI) instead of web interface", data => map.Add((data != null).ToString(), x => x.UseTui) },
                { "delivertostdout=", "Specifies mailboxes (comma-separated) or '*' to output received raw message content to stdout", data => map.Add(data, x => x.ServerOptions.DeliverToStdout) },
                { "exitafter=", "Specifies the number of messages to receive before exiting the application (used with delivertostdout)", data => map.Add(data, x => x.ServerOptions.ExitAfterMessages) },
                { "oauth2authority=", "OAuth2/XOAUTH2 Identity Provider authority URL for token validation (e.g., https://login.microsoftonline.com/common/v2.0)", data => map.Add(data, x => x.ServerOptions.OAuth2Authority) },
                { "oauth2audience=", "OAuth2/XOAUTH2 expected audience value for token validation", data => map.Add(data, x => x.ServerOptions.OAuth2Audience) },
                { "oauth2issuer=", "OAuth2/XOAUTH2 expected issuer value for token validation (optional, defaults to authority's issuer)", data => map.Add(data, x => x.ServerOptions.OAuth2Issuer) }
            };

            if (!isDesktopApp)
            {
                options.Add("service", "Required when running as a Windows service (started by the Service Control Manager). To install the service use --install-service.", _ => { });
                options.Add("install-service", "Installs Huherko FakeSMTP as a Windows service and exits. Requires administrator privileges. Windows only.", _ => { });
                options.Add("bootstrap-admin", "Creates the first administrator and exits. Requires --admin-user. The password and its confirmation are read from stdin (hidden when interactive, otherwise two lines). Never pass the password as an argument.", data => map.Add((data != null).ToString(), x => x.BootstrapAdmin));
                options.Add("reset-admin-password", "Recovery when no administrator can sign in: makes --admin-user an enabled, unlocked administrator with a new password (creates the account if missing), revokes its web sessions, writes an audit event and exits. Run locally on the server; the password and its confirmation are read from stdin only.", data => map.Add((data != null).ToString(), x => x.ResetAdminPassword));
                options.Add("admin-user=", "Login for --bootstrap-admin or --reset-admin-password.", data => map.Add(data, x => x.AdminUser));
                options.Add("generate-password", "With --bootstrap-admin: reads nothing from stdin, generates a one-time password and saves it in initial-admin-password.txt in the data directory. It has to be changed at the first sign-in; the file is deleted then.", data => map.Add((data != null).ToString(), x => x.GeneratePassword));
                options.Add("deployment-info", "Prints installation info as JSON (effective SMTP/IMAP/POP3 listeners, web URLs, bootstrap state) and exits. Used by the deploy/windows scripts. Contains no passwords, tokens or messages.", _ => { });
                options.Add("uninstall-service", "Uninstalls the Huherko FakeSMTP Windows service and exits. Requires administrator privileges. Windows only.", _ => { });

                options.Add(
                 "urls=", "The URLs the web interface should listen on. For example, http://localhost:123. Use `*` in place of hostname to listen for requests on any IP address or hostname using the specified port and protocol (for example, http://*:5000). Separate multiple values with ;. For info about HTTPS see https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/kestrel/endpoints?view=aspnetcore-8.0#configure-https-in-appsettingsjson", data => map.Add(data, x => x.Urls));

                options.Add(
                 "basepath=", "Specifies the virtual path from web server root where Huherko FakeSMTP web interface will be hosted. e.g. \"/\" or \"/fakesmtp\"", data => map.Add(data, x => x.ServerOptions.BasePath));

            }


            try
            {
                List<string> badArgs = options.Parse(args);
                if (badArgs.Any())
                {
                    errorStream.WriteLine("Unrecognised command line arguments: " + string.Join(" ", badArgs));
                    hadBadArgs = true;
                }

            }
            catch (OptionException e)
            {
                errorStream.WriteLine("Invalid command line: " + e.Message);
                hadBadArgs = true;
            }

            if (help || hadBadArgs)
            {
                errorStream.WriteLine();
                errorStream.WriteLine(" > For information about default values see documentation in appsettings.json.");
                errorStream.WriteLine();
                options.WriteOptionDescriptions(errorStream);
                throw new CommandLineOptionsException(errorStream.ToString()) { IsHelpRequest = help };
            }
            else
            {
                // Write help hint to stderr when delivertostdout is enabled, stdout otherwise
                var hintOutput = deliverToStdout ? Console.Error : Console.Out;
                hintOutput.WriteLine();
                hintOutput.WriteLine(" > For help use argument --help");
                hintOutput.WriteLine();
            }

            return map;
        }
    }
}