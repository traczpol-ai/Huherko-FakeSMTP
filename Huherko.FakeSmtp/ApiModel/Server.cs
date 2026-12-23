using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Settings;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Huherko.FakeSmtp.ApiModel
{
    public class Server
    {
        public bool SettingsAreEditable { get; internal set; }

        public IDictionary<string, string> LockedSettings { get; internal set; }

        public bool IsRunning { get; set; }

        public string Exception { get; internal set; }

        public int Port { get; set; }

        public string HostName { get; set; }

        public bool AllowRemoteConnections { get; set; }

        public string BindAddress { get; set; }

        public int NumberOfMessagesToKeep { get; set; }

        public int NumberOfSessionsToKeep { get; set; }

        public int? ImapPort { get; set; }
        public int? Pop3Port { get; set; }
        public string ImapTlsMode { get; set; }
        public string Pop3TlsMode { get; set; }
        public bool Pop3SecureConnectionRequired { get; set; }

        /// <summary>R5-006: IMAP odrzuca logowanie, dopóki połączenie nie jest szyfrowane.</summary>
        public bool ImapSecureConnectionRequired { get; set; }

        public bool DisableMessageSanitisation { get; set; }
        public string TlsMode { get; set; }
        public bool AuthenticationRequired { get; set; }
        public string CredentialsValidationExpression { get; set; }
        public bool SecureConnectionRequired { get; set; }
        public string RecipientValidationExpression { get; set; }
        public string MessageValidationExpression { get; set; }
		public bool DisableIPv6 { get; set; }

        /// <summary>Etap 10b (ADR-028): maksymalny rozmiar wiadomości SMTP w bajtach; 0 albo null = bez limitu.</summary>
        public long? MaxMessageSize { get; set; }

        /// <summary>Etap 14 (ADR-034): dni przechowywania wiadomości, 0 = bez limitu; null w żądaniu = bez zmian.</summary>
        public int? MessageRetentionDays { get; set; }

        /// <summary>Etap 14: limit miejsca na wiadomości w MB, 0 = bez limitu; null w żądaniu = bez zmian.</summary>
        public int? MessageRetentionMaxStorageMb { get; set; }

        /// <summary>Etap 14: <c>WarnOnly</c> albo <c>DeleteOldest</c>; null w żądaniu = bez zmian.</summary>
        public string MessageRetentionOverflowAction { get; set; }

        /// <summary>Etap 14: dni przechowywania audit logu, 0 = zawsze, inaczej 30–3650; null w żądaniu = bez zmian.</summary>
        public int? AuditRetentionDays { get; set; }

        /// <summary>ADR-093: write every log also to files; null in a request = no change.</summary>
        public bool? FileLogEnabled { get; set; }

        /// <summary>ADR-093: <c>Json</c>, <c>Ecs</c>, <c>Gelf</c>, <c>Cef</c> or <c>Leef</c>; null in a request = no change.</summary>
        public string FileLogFormat { get; set; }

        /// <summary>ADR-093: full path of the folder with the log files, only for an administrator. Read only: it is set in the settings file or on the command line.</summary>
        public string FileLogDirectory { get; set; }

        /// <summary>ADR-093: days to keep archived log files, 1-3650; null in a request = no change.</summary>
        public int? FileLogRetentionDays { get; set; }

        /// <summary>ADR-093: size of one log file in MB, 1-1024; null in a request = no change.</summary>
        public int? FileLogMaxFileSizeMb { get; set; }

        /// <summary>ADR-093: disk space of all log files in MB; null in a request = no change.</summary>
        public int? FileLogMaxTotalSizeMb { get; set; }
        public UserOptions[] Users { get; set; }

        public MailboxOptions[] Mailboxes { get; set; }

        /// <summary>
        /// Etap 10b (ADR-012, ADR-028): zgoda administratora na zewnętrzny relay i dostarczanie. Domyślnie false.
        /// </summary>
        public bool RelayEnabled { get; set; }

        /// <summary>
        /// Etap 10b (ADR-028): czy wiadomość może teraz wyjść na zewnątrz (zgoda administratora; serwer SMTP wskazuje każda reguła, ADR-090). Tylko do odczytu.
        /// </summary>
        public bool RelayExternalDeliveryAllowed { get; internal set; }



        public string[] RelayAutomaticEmails { get; set; }




        public string RelayAutomaticRelayExpression { get; set; }
        public bool WebAuthenticationRequired { get; set; }
        public bool DeliverMessagesToUsersDefaultMailbox { get; set; }
        public bool DesktopMinimiseToTrayIcon { get;  set; }
        public bool IsDesktopApp { get; internal set; }
        public bool SmtpAllowAnyCredentials { get; set; }

        public string[] SmtpEnabledAuthTypesWhenSecureConnection { get; set; }
        public string[] SmtpEnabledAuthTypesWhenNotSecureConnection { get; set; }

        public string CurrentUserName { get; set; }

        public string CurrentUserDefaultMailboxName { get; set; }
        public string HtmlValidateConfig { get; set; }
        public bool DisableHtmlValidation { get; set; }
        public bool DisableHtmlCompatibilityCheck { get; set; }
        public string CommandValidationExpression { get; set; }
        
        public string OAuth2Authority { get; set; }
        public string OAuth2Audience { get; set; }
        public string OAuth2Issuer { get; set; }
    }

}
