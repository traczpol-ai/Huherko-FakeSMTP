using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp
{
    public class CommandLineOptions
    {
        public ServerOptionsSource ServerOptions { get; set; }
        public RelayOptionsSource RelayOptions { get; set; }

        public DesktopOptionsSource DesktopOptions { get; set; }

        public string Urls { get; set; }

        public bool NoUserSettings { get; set; }
        public bool DebugSettings { get; set; }
        public string BaseAppDataPath { get; set; }
        public string InstallPath { get; set; }
        public string ApplicationName { get; set; }
        public bool IsDesktopApp { get; set; }
        public bool UseTui { get; set; }

        /// <summary>Etap 3b: tryb jednorazowego utworzenia pierwszego administratora (hasło tylko ze stdin).</summary>
        public bool BootstrapAdmin { get; set; }

        /// <summary>O7 (ADR-039): odzyskanie dostępu administratora (hasło tylko ze stdin).</summary>
        public bool ResetAdminPassword { get; set; }

        public string AdminUser { get; set; }

        public bool GeneratePassword { get; set; }
    }
}