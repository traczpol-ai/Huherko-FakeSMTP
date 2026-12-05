using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Service;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.SecurityGaps
{
    /// <summary>
    /// NAPRAWIONE w etapie 4 (ADR-020): GET /api/server (ServerController.GetServer) nie zwraca haseł kont
    /// SMTP/IMAP (Users[].Password) ani hasła relay (RelayPassword), ani administratorowi, ani zwykłemu
    /// użytkownikowi. Zwykły użytkownik nie dostaje też listy kont, konfiguracji relay i skryptów walidacji.
    /// Wcześniej (etap 2) test charakteryzował lukę: oba hasła były w odpowiedzi.
    /// </summary>
    [Trait(SecurityGapTraits.Category, SecurityGapTraits.FixedCategory)]
    [Trait(SecurityGapTraits.ExpectedToChangeIn, "Etap 4")]
    [Trait(SecurityGapTraits.GapRequirement, "API-SERVER-SECRETS")]
    public class ServerApiHidesSecretsTests
    {
        private const string UserPassword = "alice-plaintext-password";
        private const string RelayPassword = "relay-plaintext-password";

        private static ServerController CreateController(string role)
        {
            var serverOptions = new ServerOptions
            {
                Users = new[] { new UserOptions { Username = "alice", Password = UserPassword, DefaultMailbox = "Default" } },
            };
            var relayOptions = new RelayOptions { SmtpServer = "relay.example.test", Login = "relay-user", Password = RelayPassword };

            var hostingEnvironmentHelper = Substitute.For<IHostingEnvironmentHelper>();
            // Ustawienia zablokowane: GetLockedSettings nie czyta wtedy zmiennych środowiskowych ani linii poleceń.
            hostingEnvironmentHelper.SettingsAreEditable.Returns(false);

            var controller = new ServerController(
                Substitute.For<IFakeSmtpServer>(),
                imapServer: null,
                pop3Server: null,
                new TestOptionsMonitor<ServerOptions>(serverOptions),
                new TestOptionsMonitor<RelayOptions>(relayOptions),
                new TestOptionsMonitor<DesktopOptions>(new DesktopOptions()),
                commandLineOptions: null,
                new CommandLineOptions(),
                hostingEnvironmentHelper);

            if (role != null)
            {
                var user = new AppUser
                {
                    UserName = "web-" + role.ToLowerInvariant(),
                    NormalizedUserName = "WEB-" + role.ToUpperInvariant(),
                    RoleId = role == Role.AdministratorName ? Role.AdministratorId : Role.UserId,
                };
                controller.ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext { User = AppAuth.CreatePrincipal(user) },
                };
            }

            return controller;
        }

        [Theory]
        [InlineData(Role.AdministratorName)]
        [InlineData(Role.UserName)]
        [InlineData(null)]
        public void GetServer_DoesNotReturnUserPasswords(string role)
        {
            var result = CreateController(role).GetServer();

            Assert.DoesNotContain(result.Users, u => u.Password != null);
        }

        [Fact]
        public void GetServer_ForAdministrator_ListsUsersWithoutPasswords_AndDoesNotMutateOptions()
        {
            var controller = CreateController(Role.AdministratorName);

            var result = controller.GetServer();

            var alice = Assert.Single(result.Users);
            Assert.Equal("alice", alice.Username);
            Assert.Null(alice.Password);
            Assert.Equal("relay-user", result.RelayLogin);
            // Drugie wywołanie: maskowanie nie zmieniło obiektów w IOptionsMonitor.
            Assert.Single(controller.GetServer().Users);
        }

        [Theory]
        [InlineData(Role.AdministratorName)]
        [InlineData(Role.UserName)]
        public void GetServer_DoesNotReturnRelayPassword(string role)
        {
            var result = CreateController(role).GetServer();

            Assert.Null(result.RelayPassword);
        }

        [Fact]
        public void GetServer_ForUser_HidesAccountsRelayAndScripts()
        {
            var result = CreateController(Role.UserName).GetServer();

            Assert.Empty(result.Users);
            Assert.Null(result.RelaySmtpServer);
            Assert.Null(result.RelayLogin);
            Assert.Null(result.CredentialsValidationExpression);
            Assert.False(result.SettingsAreEditable);
        }

        [Theory]
        [InlineData(Role.AdministratorName)]
        [InlineData(Role.UserName)]
        public void GetServer_SerializedJson_ContainsNoSecrets(string role)
        {
            var result = CreateController(role).GetServer();

            // Tak samo jak ASP.NET Core serializuje odpowiedź API (camelCase, JsonSerializerDefaults.Web).
            var json = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));

            Assert.DoesNotContain(UserPassword, json);
            Assert.DoesNotContain(RelayPassword, json);
        }

        [Fact]
        public void MergeSecrets_KeepsExistingPasswords_WhenClientSendsNone()
        {
            var current = new ServerOptions { Users = new[] { new UserOptions { Username = "alice", Password = UserPassword } } };
            var relay = new RelayOptions { Login = "relay-user", Password = RelayPassword };
            var update = new ApiModel.Server
            {
                Users = new[] { new UserOptions { Username = "ALICE", Password = null }, new UserOptions { Username = "bob", Password = "bob-new" } },
                RelayLogin = "relay-user",
                RelayPassword = "",
            };

            Assert.Null(ServerController.MergeSecrets(update, current, relay));

            Assert.Equal(UserPassword, update.Users.Single(u => u.Username == "ALICE").Password);
            Assert.Equal("bob-new", update.Users.Single(u => u.Username == "bob").Password);
            Assert.Equal(RelayPassword, update.RelayPassword);
        }

        [Fact]
        public void MergeSecrets_RejectsNewUserWithoutPassword_AndClearsRelayPasswordWithLogin()
        {
            var current = new ServerOptions { Users = new UserOptions[0] };
            var relay = new RelayOptions { Login = "relay-user", Password = RelayPassword };

            var update = new ApiModel.Server { Users = new[] { new UserOptions { Username = "carol" } } };
            Assert.NotNull(ServerController.MergeSecrets(update, current, relay));

            var clearRelay = new ApiModel.Server { Users = new UserOptions[0], RelayLogin = "", RelayPassword = null };
            Assert.Null(ServerController.MergeSecrets(clearRelay, current, relay));
            Assert.Null(clearRelay.RelayPassword);
        }
    }
}
