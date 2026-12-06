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

        /// <summary>ADR-048: relay włączony, ale administrator nie zdefiniował żadnej włączonej reguły.</summary>
        public const string NoRulesMessage =
            "External relay is enabled, but no relay rules are defined. Nothing leaves Huherko FakeSMTP until an administrator adds rules in the Relay rules tab.";

        /// <summary>ADR-048: komunikat dla adresów, których nie dopuszcza żadna reguła FORWARD.</summary>
        public static string NotAllowedByRules(System.Collections.Generic.IReadOnlyCollection<string> recipients)
        {
            string list = recipients == null || recipients.Count == 0 ? "(no recipients)" : string.Join(", ", System.Linq.Enumerable.Take(recipients, 20));
            return $"Relay rules do not allow sending to: {list}. An administrator can add a matching rule in the Relay rules tab.";
        }

        /// <summary>Czy komunikat dotyczy blokady przez reguły relay (a nie braku zgody lub serwera).</summary>
        public static bool IsRuleBlock(string message) =>
            message != null && (message == NoRulesMessage || message.StartsWith("Relay rules do not allow", StringComparison.Ordinal));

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
