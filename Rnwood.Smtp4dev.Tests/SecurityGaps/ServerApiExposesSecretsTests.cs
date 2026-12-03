using System.Text.Json;
using NSubstitute;
using Rnwood.Smtp4dev.Controllers;
using Rnwood.Smtp4dev.Server;
using Rnwood.Smtp4dev.Server.Settings;
using Rnwood.Smtp4dev.Service;
using Rnwood.Smtp4dev.Tests.TestHelpers;
using Xunit;

namespace Rnwood.Smtp4dev.Tests.SecurityGaps
{
    /// <summary>
    /// LUKA: GET /api/server (ServerController.GetServer) zwraca hasła użytkowników (Users[].Password)
    /// i hasło relay (RelayPassword) każdemu, kto ma dostęp do API (domyślnie bez logowania).
    /// Docelowo (etap 4, ustawienia tylko dla Admin, sekrety maskowane): brak haseł w odpowiedzi.
    /// </summary>
    [Trait(SecurityGapTraits.Category, SecurityGapTraits.CharacterizationCategory)]
    [Trait(SecurityGapTraits.ExpectedToChangeIn, "Etap 4")]
    [Trait(SecurityGapTraits.GapRequirement, "API-SERVER-SECRETS")]
    public class ServerApiExposesSecretsTests
    {
        private const string UserPassword = "alice-plaintext-password";
        private const string RelayPassword = "relay-plaintext-password";

        private static ServerController CreateController()
        {
            var serverOptions = new ServerOptions
            {
                Users = new[] { new UserOptions { Username = "alice", Password = UserPassword, DefaultMailbox = "Default" } },
            };
            var relayOptions = new RelayOptions { SmtpServer = "relay.example.test", Login = "relay-user", Password = RelayPassword };

            var hostingEnvironmentHelper = Substitute.For<IHostingEnvironmentHelper>();
            // Ustawienia zablokowane: GetLockedSettings nie czyta wtedy zmiennych środowiskowych ani linii poleceń.
            hostingEnvironmentHelper.SettingsAreEditable.Returns(false);

            return new ServerController(
                Substitute.For<ISmtp4devServer>(),
                imapServer: null,
                pop3Server: null,
                new TestOptionsMonitor<ServerOptions>(serverOptions),
                new TestOptionsMonitor<RelayOptions>(relayOptions),
                new TestOptionsMonitor<DesktopOptions>(new DesktopOptions()),
                commandLineOptions: null,
                new CommandLineOptions(),
                hostingEnvironmentHelper);
        }

        [Fact]
        public void SecurityGap_GetServer_ReturnsUserPasswordsInPlainText()
        {
            var result = CreateController().GetServer();

            // OBECNIE: hasło użytkownika w odpowiedzi. DOCELOWO: brak pola Password lub wartość maskowana.
            Assert.Contains(result.Users, u => u.Username == "alice" && u.Password == UserPassword);
        }

        [Fact]
        public void SecurityGap_GetServer_ReturnsRelayPasswordInPlainText()
        {
            var result = CreateController().GetServer();

            // OBECNIE: hasło relay w odpowiedzi. DOCELOWO: puste/maskowane, a zapis bez zmiany hasła go nie kasuje.
            Assert.Equal(RelayPassword, result.RelayPassword);
        }

        [Fact]
        public void SecurityGap_GetServer_SerializedJson_ContainsSecrets()
        {
            var result = CreateController().GetServer();

            // Tak samo jak ASP.NET Core serializuje odpowiedź API (camelCase, JsonSerializerDefaults.Web).
            var json = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));

            // OBECNIE: oba sekrety trafiają do JSON zwracanego klientowi. DOCELOWO: żaden.
            Assert.Contains(UserPassword, json);
            Assert.Contains(RelayPassword, json);
        }
    }
}
