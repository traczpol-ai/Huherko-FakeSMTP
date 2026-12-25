using System;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Dynamic;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Huherko.FakeSmtp.Server.Settings
{
    public record ServerOptions
    {
        private string database = "database.db";

        public string Urls { get; set; }

        /// <summary>ADR-052: adresy https:// panelu używają certyfikatu TLS serwera (jak SMTP/IMAP/POP3). Domyślnie wyłączone.</summary>
        public bool WebHttps { get; set; } = false;

        /// <summary>ADR-052: żądania http:// do panelu są przekierowywane na https:// (wymaga WebHttps i adresu https w Urls).</summary>
        public bool WebHttpsRedirect { get; set; } = false;

        public int Port { get; set; } = 25;
        public bool AllowRemoteConnections { get; set; } = true;
        public string BindAddress { get; set; }

        public string Database { get => database?.Trim('"'); set => database = value; }
        /// <summary>Limit wiadomości na mailbox. Etap 14 (ADR-034): 0 = bez limitu (domyślnie); upstream miał 100 i 0 kasowało wszystko.</summary>
        public int NumberOfMessagesToKeep { get; set; } = 0;
        public int NumberOfSessionsToKeep { get; set; } = 100;

        public string BasePath { get; set; } = "/";

        public TlsMode TlsMode { get; set; } = TlsMode.None;

        public TlsMode Pop3TlsMode { get; set; } = TlsMode.StartTls;

        /// <summary>TLS domyślnego listenera IMAP (None, StartTls, ImplicitTls); niezależny od <see cref="TlsMode"/> (SMTP).</summary>
        public TlsMode ImapTlsMode { get; set; } = TlsMode.StartTls;

        [AllowNull]
        public string SslProtocols { get; set; } = null;

        public string TlsCipherSuites { get; set; } = "";

        public string TlsCertificateStoreThumbprint { get; set; }
        public string TlsCertificate { get; set; }
        public string TlsCertificatePrivateKey { get; set; }

        public string TlsCertificatePassword { get; set; } = "";

        /// <summary>
        /// ADR-047: certyfikat TLS wgrany przez administratora w Web UI (plik PFX bez hasła w katalogu danych, ścieżka
        /// względna wobec katalogu danych). Ma pierwszeństwo przed <see cref="TlsCertificateStoreThumbprint"/> i
        /// <see cref="TlsCertificate"/>; ustawiany i czyszczony wyłącznie przez api/admin/tls-certificate.
        /// </summary>
        public string TlsManagedCertificate { get; set; }

        public string HostName { get; set; } = Dns.GetHostName();

        public int? ImapPort { get; set; } = 143;
        public int? Pop3Port { get; set; } = 110;

        public bool RecreateDb { get; set; }

        public bool LockSettings { get; set; } = false;

        public bool DisableMessageSanitisation { get; set; } = false;
        public string CredentialsValidationExpression { get; set; }
        public bool AuthenticationRequired { get; set; } = false;
        public bool SecureConnectionRequired { get; set; } = false;

        public bool SmtpAllowAnyCredentials { get; set; }
        public string RecipientValidationExpression { get; set; }

        public string MessageValidationExpression { get; set; }

        public string CommandValidationExpression { get; set; }
        public bool DisableIPv6 { get; set; } = false;

        /// <summary>
        /// Etap 8 (ADR-025): anonimowy IMAP (dowolny login spoza kont z bazy) dostaje widok mailboxa jak w upstream,
        /// tylko do odczytu. Domyślnie wyłączone; włączenie wyłącznie przez konfigurację (nie przez API/UI).
        /// </summary>
        public bool ImapAllowAnonymous { get; set; } = false;

        /// <summary>
        /// Etap 9 (ADR-026): anonimowy POP3 (dowolny login spoza kont z bazy) dostaje widok mailboxa jak w upstream,
        /// tylko do odczytu (bez DELE). Domyślnie wyłączone; włączenie wyłącznie przez konfigurację (nie przez API/UI).
        /// </summary>
        public bool Pop3AllowAnonymous { get; set; } = false;

        /// <summary>
        /// Etap 9 (ADR-009, ADR-026): POP3 <c>DELE</c> w ogóle dozwolone. Domyślnie wyłączone (<c>-ERR</c>). Po włączeniu
        /// usuwać może Administrator i User z uprawnieniem <c>CanDeleteMessages</c>, tylko w swoim zakresie, przy QUIT.
        /// </summary>
        public bool Pop3DeleteEnabled { get; set; } = false;

        public UserOptions[] Users { get; set; } = [];

        public bool WebAuthenticationRequired { get; set; } = false;

        /// <summary>
        /// ADR-083: dostęp zewnętrzny do <c>/api/*</c> tylko z tokenem API. Żądanie uwierzytelnione cookie sesji jest
        /// przyjmowane wyłącznie z panelu w przeglądarce (nagłówek <c>Sec-Fetch-Site</c>: <c>same-origin</c> albo
        /// <c>none</c>), co obejmuje API Browser. Domyślnie włączone; wyłączenie (<c>false</c>) przywraca upstreamowy
        /// dostęp skryptów przez cookie i służy wyłącznie testom i migracji starych integracji.
        /// </summary>
        public bool RequireApiTokenForExternalClients { get; set; } = true;

        /// <summary>
        /// ADR-097: gdy przy starcie nie ma administratora, serwer sam tworzy konto <c>admin</c> z losowym hasłem w pliku
        /// <c>initial-admin-password.txt</c> w katalogu danych (zmiana hasła wymagana przy pierwszym logowaniu).
        /// Włączone w obrazach Dockera, gdzie nie ma osobnego kroku instalacji; poza nimi domyślnie wyłączone.
        /// </summary>
        public bool CreateInitialAdministrator { get; set; }
        
        /// <summary>
        /// DEPRECATED: Use mailbox configuration with AuthenticatedUsers property instead for better flexibility.
        /// When true, authenticated SMTP sessions will deliver messages to the user's DefaultMailbox, 
        /// bypassing all mailbox routing rules including header filters.
        /// For more flexible routing that allows header-based filtering even for authenticated users,
        /// configure mailboxes with the AuthenticatedUsers property and position them in the desired order.
        /// </summary>
        [Obsolete("Use mailbox configuration with AuthenticatedUsers property instead for better flexibility")]
        public bool DeliverMessagesToUsersDefaultMailbox { get; set; } = true;

        public string SmtpEnabledAuthTypesWhenNotSecureConnection { get; set; } = "PLAIN,LOGIN,CRAM-MD5";

        public string SmtpEnabledAuthTypesWhenSecureConnection { get; set; } = "PLAIN,LOGIN,CRAM-MD5";

        public MailboxOptions[] Mailboxes { get; set; } = [];

        public string HtmlValidateConfig { get; set; }

        public bool DisableHtmlValidation { get; set; } = false;

        public bool DisableHtmlCompatibilityCheck { get; set; } = false;

        public long? MaxMessageSize { get; set; }

        /// <summary>Security audit 2026-12 (SA-004): concurrent SMTP connections per listener; 0 = no limit.</summary>
        public int MaxConnections { get; set; } = 100;

        /// <summary>R5-009: concurrent SMTP connections from one client address (0 = no limit); stops a slow-drip client from holding every <see cref="MaxConnections"/> slot.</summary>
        public int MaxConnectionsPerClient { get; set; } = 25;

        /// <summary>S8-005: API requests per minute and signed-in account (cookie or token); 0 = no limit. Over the limit: HTTP 429 with Retry-After.</summary>
        public int ApiRateLimitPerMinute { get; set; } = 1200;

        /// <summary>S8-005: API requests per minute and client address for callers without an identity (sign-in, set-up); 0 = no limit.</summary>
        public int ApiAnonymousRateLimitPerMinute { get; set; } = 600;

        /// <summary>Security audit 2026-12 (SA-005): max-age of the Strict-Transport-Security header sent on HTTPS requests (default 180 days); 0 = do not send.</summary>
        public int HstsMaxAgeSeconds { get; set; } = 15552000;

        /// <summary>Security audit 2026-12 (SA-008): Content-Security-Policy of the panel: Enforce (default, blocks and logs violations), ReportOnly (blocks nothing, logs violations) or Off.</summary>
        public string ContentSecurityPolicyMode { get; set; } = "Enforce";

        /// <summary>Security audit 2026-12 (SA-004): recipients (RCPT TO) per message; 0 = no limit. 100 is the RFC 5321 minimum.</summary>
        public int MaxRecipientsPerMessage { get; set; } = 100;

        /// <summary>Etap 14 (ADR-034): wiadomości starsze niż tyle dni są usuwane przez zadanie retencji; 0 = bez limitu wieku.</summary>
        public int MessageRetentionDays { get; set; } = 0;

        /// <summary>Etap 14 (ADR-034): limit miejsca na treść wiadomości w MB; 0 = bez limitu.</summary>
        public int MessageRetentionMaxStorageMb { get; set; } = 0;

        /// <summary>Etap 14 (ADR-034): co zrobić po przekroczeniu limitu miejsca. Domyślnie tylko ostrzeżenie.</summary>
        public RetentionOverflowAction MessageRetentionOverflowAction { get; set; } = RetentionOverflowAction.WarnOnly;

        /// <summary>Etap 14 (ADR-033, ADR-034): wpisy audit logu starsze niż tyle dni są usuwane; 0 = przechowuj zawsze, inaczej co najmniej 30.</summary>
        public int AuditRetentionDays { get; set; } = 365;

        /// <summary>ADR-093: write every log also to files, for a log collector. Off by default.</summary>
        public bool FileLogEnabled { get; set; } = false;

        /// <summary>ADR-093: format of the log files: Json (Wazuh, Splunk, Loki, Sentinel), Ecs (Elastic, OpenSearch), Gelf (Graylog), Cef (ArcSight and others) or Leef (QRadar).</summary>
        public FileLogFormat FileLogFormat { get; set; } = FileLogFormat.Json;

        /// <summary>ADR-093: folder of the log files; empty = <c>logs</c> in the data directory. Only in the settings file or on the command line, never through the API or the panel.</summary>
        public string FileLogDirectory { get; set; }

        /// <summary>ADR-093: archived log files older than this many days are deleted.</summary>
        public int FileLogRetentionDays { get; set; } = 30;

        /// <summary>ADR-093: a log file of this size (MB) moves to the archive and a new one starts.</summary>
        public int FileLogMaxFileSizeMb { get; set; } = 50;

        /// <summary>ADR-093: disk space (MB) of all log files together; the oldest archived files are deleted first.</summary>
        public int FileLogMaxTotalSizeMb { get; set; } = 1024;

        /// <summary>The settings that the mail servers use. A change of the log files alone must not restart the servers and close their connections.</summary>
        internal ServerOptions WithoutFileLog() => this with
        {
            FileLogEnabled = false, FileLogFormat = FileLogFormat.Json, FileLogDirectory = null,
            FileLogRetentionDays = 0, FileLogMaxFileSizeMb = 0, FileLogMaxTotalSizeMb = 0,
        };

        /// <summary>Etap 14 (ADR-034): odstęp między przebiegami zadania retencji w minutach (tylko konfiguracja).</summary>
        public int RetentionCheckIntervalMinutes { get; set; } = 60;

        /// <summary>ADR-064: po ilu godzinach gotowy plik eksportu jest usuwany z serwera.</summary>
        public int ExportRetentionHours { get; set; } = 24;

        /// <summary>ADR-064: największa liczba wiadomości w jednym eksporcie.</summary>
        public int ExportMaxMessages { get; set; } = 100000;

        /// <summary>ADR-064: ile zadań eksportu działa jednocześnie.</summary>
        public int ExportMaxConcurrentJobs { get; set; } = 2;
        
        public bool ValidateBareLineFeed { get; set; } = false;

        public bool Pop3SecureConnectionRequired { get; set; } = true;

        /// <summary>R5-006: IMAP odrzuca LOGIN i AUTHENTICATE (hasło albo token w jawnym tekście), dopóki połączenie nie jest szyfrowane (STARTTLS lub implicit TLS). Jak <see cref="Pop3SecureConnectionRequired"/>.</summary>
        public bool ImapSecureConnectionRequired { get; set; } = true;

        public string DeliverToStdout { get; set; } = "";

        public int? ExitAfterMessages { get; set; }

        /// <summary>
        /// OAuth2/XOAUTH2 Identity Provider (IDP) Authority URL for token validation.
        /// Example: https://login.microsoftonline.com/common/v2.0 for Azure AD
        /// When SmtpAllowAnyCredentials is false, tokens will be validated against this IDP.
        /// </summary>
        public string OAuth2Authority { get; set; }

        /// <summary>
        /// OAuth2/XOAUTH2 Audience value for token validation.
        /// The token must be issued for this audience to be accepted.
        /// </summary>
        public string OAuth2Audience { get; set; }

        /// <summary>
        /// OAuth2/XOAUTH2 Issuer value for token validation.
        /// The token must be issued by this issuer to be accepted.
        /// If not specified, issuer validation is performed using the authority's discovery document.
        /// </summary>
        public string OAuth2Issuer { get; set; }
    }

}

namespace Huherko.FakeSmtp.Server.Settings
{
    /// <summary>ADR-093: format of the log files.</summary>
    public enum FileLogFormat
    {
        /// <summary>One flat JSON object per line.</summary>
        Json,

        /// <summary>Elastic Common Schema.</summary>
        Ecs,

        /// <summary>Graylog Extended Log Format 1.1.</summary>
        Gelf,

        /// <summary>ArcSight Common Event Format.</summary>
        Cef,

        /// <summary>IBM QRadar Log Event Extended Format 2.0.</summary>
        Leef,
    }

    /// <summary>Reakcja na przekroczenie limitu miejsca wiadomości (etap 14, ADR-034).</summary>
    public enum RetentionOverflowAction
    {
        /// <summary>Tylko ostrzeżenie w logu, audycie i diagnostyce; nic nie jest usuwane.</summary>
        WarnOnly,

        /// <summary>Usuwanie najstarszych wiadomości, aż zajętość spadnie poniżej limitu.</summary>
        DeleteOldest,
    }
}
