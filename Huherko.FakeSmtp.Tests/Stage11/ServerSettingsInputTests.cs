using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Listeners;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Service;
using Huherko.FakeSmtp.Tests.Server.Listeners;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Stage11
{
    /// <summary>
    /// S11-014: <c>POST /api/server</c> with missing or unknown values ended with status 500. Both are refused
    /// with 400 before the settings file is touched, because the request replaces all settings.
    /// </summary>
    public class ServerSettingsInputTests
    {
        private sealed class SettingsFileReached : Exception
        {
        }

        private static async Task<ServerController> CreateAsync()
        {
            int port = ListenerTestPorts.Free();
            var monitor = new TestOptionsMonitor<ServerOptions>(ListenerTestPorts.Options(port));
            var addresses = new FakeLocalAddresses();
            var store = new InMemoryListenerStore();
            await store.ListAsync();
            var hosting = Substitute.For<IHostingEnvironmentHelper>();
            hosting.SettingsAreEditable.Returns(true);
            hosting.GetDefaultSettingsFilePath().Returns(_ => throw new SettingsFileReached());
            hosting.GetEditableSettingsFilePath().Returns(_ => throw new SettingsFileReached());
            var controller = new ServerController(Substitute.For<IFakeSmtpServer>(), imapServer: null, pop3Server: null, monitor,
                new TestOptionsMonitor<RelayOptions>(new RelayOptions()), new TestOptionsMonitor<DesktopOptions>(new DesktopOptions()),
                CommandLineParser.TryParseCommandLine(Array.Empty<string>(), false), new CommandLineOptions(), hosting,
                new ListenerManager(store, monitor, new ListenerValidator(addresses), addresses));
            var admin = new AppUser { UserName = "admin", NormalizedUserName = "ADMIN", RoleId = Role.AdministratorId };
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AppAuth.CreatePrincipal(admin) } };
            return controller;
        }

        [Fact]
        public async Task CompleteSettings_AreAccepted()
        {
            ServerController controller = await CreateAsync();
            var update = controller.GetServer();

            // Reaching the settings file proves that validation accepted the request.
            controller.Invoking(c => c.UpdateServer(update)).Should().Throw<SettingsFileReached>();
        }

        [Fact]
        public async Task MissingRequiredFields_AreABadRequest_AndNothingIsSaved()
        {
            ServerController controller = await CreateAsync();

            controller.UpdateServer(new ApiModel.Server()).Should().BeOfType<BadRequestObjectResult>();
            foreach (Action<ApiModel.Server> clear in new Action<ApiModel.Server>[]
                     {
                         s => s.TlsMode = null, s => s.Pop3TlsMode = null, s => s.RelayAutomaticEmails = null,
                         s => s.SmtpEnabledAuthTypesWhenNotSecureConnection = null, s => s.SmtpEnabledAuthTypesWhenSecureConnection = null,
                     })
            {
                var update = controller.GetServer();
                clear(update);
                controller.UpdateServer(update).Should().BeOfType<BadRequestObjectResult>();
            }
        }

        [Fact]
        public async Task MissingImapTlsMode_MeansTheDefault()
        {
            ServerController controller = await CreateAsync();
            var update = controller.GetServer();
            update.ImapTlsMode = null;

            controller.Invoking(c => c.UpdateServer(update)).Should().Throw<SettingsFileReached>();
        }

        [Theory]
        [InlineData("Bogus")]
        [InlineData("")]
        [InlineData(" ")]
        [InlineData("99")]
        [InlineData("starttls")]
        public async Task UnknownSmtpTlsMode_IsABadRequest(string value)
        {
            ServerController controller = await CreateAsync();
            var update = controller.GetServer();
            update.TlsMode = value;

            controller.UpdateServer(update).Should().BeOfType<BadRequestObjectResult>()
                .Which.Value.Should().BeOfType<string>().Which.Should().StartWith("tlsMode");
        }

        [Fact]
        public async Task UnknownImapAndPop3TlsMode_AreBadRequests()
        {
            ServerController controller = await CreateAsync();
            var imap = controller.GetServer();
            imap.ImapTlsMode = "Bogus";
            controller.UpdateServer(imap).Should().BeOfType<BadRequestObjectResult>();

            var pop3 = controller.GetServer();
            pop3.Pop3TlsMode = "Bogus";
            controller.UpdateServer(pop3).Should().BeOfType<BadRequestObjectResult>();
        }
    }
}
