using System;

namespace Huherko.FakeSmtp.Server.Relay
{
    /// <summary>
    /// Etap 10b (ADR-012, ADR-028): próba wysłania wiadomości na zewnątrz (relay, odpowiedź, nowa wiadomość),
    /// gdy administrator nie włączył zewnętrznego dostarczania albo nie skonfigurował serwera SMTP.
    /// Kontrolery zamieniają ją na 409 z czytelnym komunikatem.
    /// </summary>
    public class ExternalDeliveryDisabledException : InvalidOperationException
    {
        public ExternalDeliveryDisabledException(string message) : base(message)
        {
        }

        public const string DisabledMessage =
            "External relay and delivery are disabled. An administrator must turn on 'Allow external relay and delivery' in Settings > Message Relay before messages can leave Huherko FakeSMTP.";

        public const string NotConfiguredMessage =
            "External relay and delivery are enabled, but no relay SMTP server is configured. Set the SMTP server in Settings > Message Relay.";

        /// <summary>Zwraca komunikat blokady albo null, gdy wysyłka na zewnątrz jest dozwolona.</summary>
        public static string GetBlockedReason(Settings.RelayOptions options)
        {
            if (options == null || !options.Enabled)
            {
                return DisabledMessage;
            }

            if (string.IsNullOrEmpty(options.SmtpServer))
            {
                return NotConfiguredMessage;
            }

            return null;
        }
    }
}
