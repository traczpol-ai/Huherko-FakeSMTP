using Ardalis.GuardClauses;
using MailKit.Security;
using System.Text.Json.Serialization;

namespace Huherko.FakeSmtp.Server.Settings
{
    public record RelayOptions
    {
        private int smtpPort = 25;

        [JsonIgnore]
        public bool IsEnabled => SmtpServer != string.Empty;

        /// <summary>
        /// Etap 10b (ADR-012, ADR-028): jawna zgoda administratora na wyjście wiadomości poza Huherko FakeSMTP
        /// (auto-relay, ręczny relay, odpowiedź i nowa wiadomość). Domyślnie wyłączona: bez niej
        /// żadna wiadomość nie opuszcza serwera, nawet gdy <see cref="SmtpServer"/> jest ustawiony.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Czy wiadomości mogą teraz wychodzić na zewnątrz: zgoda administratora i skonfigurowany serwer SMTP.
        /// </summary>
        [JsonIgnore]
        public bool IsExternalDeliveryAllowed => Enabled && !string.IsNullOrEmpty(SmtpServer);

        public string SmtpServer { get; set; } = string.Empty;

        public int SmtpPort
        {
            get => smtpPort;
            set
            {
                Guard.Against.OutOfRange(value, nameof(SmtpPort), 1, 65535);
                smtpPort = value;
            }
        }

        public SecureSocketOptions TlsMode { get; set; } = SecureSocketOptions.Auto;
      
        public string[] SslCipherSuitesPolicy { get; set; } = System.Array.Empty<string>();

        public bool CheckCertificateRevocation { get; set; } = true;
        
        /// <summary>
        /// Upstream: adresy przekazywane automatycznie. Od ADR-048 IGNOROWANE (zostaje tylko dla zgodności plików
        /// ustawień): o przekazywaniu decydują wyłącznie reguły relay administratora; przy starcie jest ostrzeżenie.
        /// </summary>
        public string[] AutomaticEmails { get; set; } = System.Array.Empty<string>();

        /// <summary>Upstream: skrypt auto-relay. Od ADR-048 IGNOROWANY, jak <see cref="AutomaticEmails"/>.</summary>
        public string AutomaticRelayExpression { get; set; }

        public string SenderAddress { get; set; } = "";

        public string Login { get; set; } = "";

        public string Password { get; set; } = "";

        [JsonIgnore]
        public string AutomaticEmailsString
        {
            get => string.Join(",", AutomaticEmails);
            set => AutomaticEmails = value.Split(',');
        }
    }
}