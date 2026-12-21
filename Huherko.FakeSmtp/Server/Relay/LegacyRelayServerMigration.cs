using System;
using System.Linq;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Settings;
using Serilog;

namespace Huherko.FakeSmtp.Server.Relay
{
    /// <summary>
    /// ADR-090: serwer relay ustawia się wyłącznie w regułach. Przy starcie reguły bez serwera (FORWARD/REDIRECT, zapisane
    /// wtedy, gdy serwer brano z ustawień) dostają dotychczasowy globalny serwer: host, port, TLS, login, hasło. Dawny
    /// adres nadawcy trafia do reguł bez własnego adresu nadawcy. Po przebiegu żadna taka reguła nie istnieje, więc
    /// migracja wykonuje się tylko raz (panel nie pozwala już zapisać reguły FORWARD/REDIRECT bez serwera).
    /// </summary>
    public static class LegacyRelayServerMigration
    {
        /// <summary>Zwraca liczbę zmienionych reguł.</summary>
        public static int Run(FakeSmtpDbContext db, RelayOptions legacy)
        {
            var needing = db.RelayRules.Where(r => r.TargetHost == null && r.Action != RelayRuleAction.BLOCK).ToList();
            if (needing.Count == 0)
            {
                if (!string.IsNullOrEmpty(legacy?.SmtpServer))
                {
                    Log.Logger.Information("The global relay SMTP server in the settings is no longer used: set the server in each relay rule.");
                }

                return 0;
            }

            if (legacy == null || string.IsNullOrEmpty(legacy.SmtpServer)
                || !RelayRuleValueNormalizer.TryNormalizeTargetHost(legacy.SmtpServer, out string host, out _))
            {
                Log.Logger.Warning("{count} relay rule(s) have no target server and no global relay server exists to copy. They do not send anything until a server is set in each rule.", needing.Count);
                return 0;
            }

            string sender = string.IsNullOrWhiteSpace(legacy.SenderAddress) ? null : AclAddressNormalizer.Normalize(legacy.SenderAddress)?.Address;
            string login = string.IsNullOrWhiteSpace(legacy.Login) ? null : legacy.Login.Trim();
            foreach (RelayRule rule in needing)
            {
                rule.TargetHost = host;
                rule.TargetPort = legacy.SmtpPort;
                rule.TargetTlsMode = legacy.TlsMode.ToString();
                rule.TargetLogin = login;
                rule.TargetPassword = login == null ? null : legacy.Password;
            }

            if (sender != null)
            {
                foreach (RelayRule rule in db.RelayRules.Where(r => r.Action != RelayRuleAction.BLOCK && r.SenderAddress == null))
                {
                    rule.SenderAddress = sender;
                }
            }

            db.SaveChanges();
            Log.Logger.Information("Copied the former global relay server {host}:{port} into {count} relay rule(s) (ADR-090).", host, legacy.SmtpPort, needing.Count);
            return needing.Count;
        }
    }
}
