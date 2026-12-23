using System.ComponentModel;
using System.Dynamic;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Ardalis.GuardClauses;
using LumiSoft.Net;

namespace Huherko.FakeSmtp.Server.Settings
{
    public record ServerOptionsSource
    {
        public string Urls { get; set; }

        public bool? WebHttps { get; set; }
        public bool? WebHttpsRedirect { get; set; }

        public int? Port { get; set; }
        public bool? AllowRemoteConnections { get; set; }
        public string BindAddress { get; set; }

        public string Database { get; set; }

        public int? NumberOfMessagesToKeep { get; set; }
        public int? NumberOfSessionsToKeep { get; set; }

        public string BasePath { get; set; }

        public TlsMode? TlsMode { get; set; }
        public TlsMode? Pop3TlsMode { get; set; }
        public TlsMode? ImapTlsMode { get; set; }

        public string TlsCertificateStoreThumbprint { get; set; }
        public string TlsCertificate { get; set; }
        public string TlsCertificatePrivateKey { get; set; }

        public string TlsCertificatePassword { get; set; }

        /// <summary>ADR-047: certyfikat TLS wgrany w Web UI (ścieżka względna wobec katalogu danych).</summary>
        public string TlsManagedCertificate { get; set; }

        public string HostName { get; set; }

        public int? ImapPort { get; set; }
        public int? Pop3Port { get; set; }
        public bool? Pop3SecureConnectionRequired { get; set; }
        public bool? ImapSecureConnectionRequired { get; set; }

        public bool? RecreateDb { get; set; }

        public bool? LockSettings { get; set; }

        public bool? DisableMessageSanitisation { get; set; }
        public string CredentialsValidationExpression { get; set; }
        public bool? AuthenticationRequired { get; set; }

        public bool? SmtpAllowAnyCredentials { get; set; }
        public bool? SecureConnectionRequired { get; set; }
        public string RecipientValidationExpression { get; set; }
        public string MessageValidationExpression { get; set; }
        public string CommandValidationExpression { get; set; }
        public bool? DisableIPv6 { get; set; }

        /// <summary>Etap 8: anonimowy IMAP tylko do odczytu (domyślnie wyłączony, tylko konfiguracja).</summary>
        public bool? ImapAllowAnonymous { get; set; }

        /// <summary>Etap 9: anonimowy POP3 tylko do odczytu (domyślnie wyłączony, tylko konfiguracja).</summary>
        public bool? Pop3AllowAnonymous { get; set; }

        /// <summary>Etap 9: POP3 DELE (domyślnie wyłączone, tylko konfiguracja).</summary>
        public bool? Pop3DeleteEnabled { get; set; }

        public UserOptions[] Users { get; set; }
        public bool? WebAuthenticationRequired { get; set; }

        public bool? DeliverMessagesToUsersDefaultMailbox { get; set; }
        public string SmtpEnabledAuthTypesWhenNotSecureConnection { get; set; }     

        public string SmtpEnabledAuthTypesWhenSecureConnection { get; set; }  

        public MailboxOptions[] Mailboxes { get; set; }

        public string SslProtocols { get; set; }

		public string TlsCipherSuites { get; set; }

        public string HtmlValidateConfig { get; set; }

        public bool? DisableHtmlValidation { get; set; }

        public bool? DisableHtmlCompatibilityCheck { get; set; }

        public long? MaxMessageSize { get; set; }

        public int? MaxConnections { get; set; }

        /// <summary>R5-009: concurrent SMTP connections from one client address (0 = no limit).</summary>
        public int? MaxConnectionsPerClient { get; set; }

        public int? ApiRateLimitPerMinute { get; set; }

        public int? ApiAnonymousRateLimitPerMinute { get; set; }

        public int? HstsMaxAgeSeconds { get; set; }

        public string ContentSecurityPolicyMode { get; set; }

        public int? MaxRecipientsPerMessage { get; set; }

        public int? MessageRetentionDays { get; set; }

        public int? MessageRetentionMaxStorageMb { get; set; }

        public RetentionOverflowAction? MessageRetentionOverflowAction { get; set; }

        public int? AuditRetentionDays { get; set; }

        public bool? FileLogEnabled { get; set; }

        public FileLogFormat? FileLogFormat { get; set; }

        public string FileLogDirectory { get; set; }

        public int? FileLogRetentionDays { get; set; }

        public int? FileLogMaxFileSizeMb { get; set; }

        public int? FileLogMaxTotalSizeMb { get; set; }

        public int? RetentionCheckIntervalMinutes { get; set; }

        public string DeliverToStdout { get; set; }

        public int? ExitAfterMessages { get; set; }

        public string OAuth2Authority { get; set; }

        public string OAuth2Audience { get; set; }

        public string OAuth2Issuer { get; set; }
    }
}
