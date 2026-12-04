using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Rnwood.Smtp4dev.Controllers;
using Rnwood.Smtp4dev.DbModel;
using Rnwood.Smtp4dev.Server;
using Rnwood.Smtp4dev.Server.Identity;
using Rnwood.Smtp4dev.Server.Listeners;
using Rnwood.Smtp4dev.Server.Settings;
using Rnwood.Smtp4dev.Service;
using Rnwood.Smtp4dev.Tests.TestHelpers;
using Xunit;

namespace Rnwood.Smtp4dev.Tests.Server.Listeners
{
    /// <summary>
    /// Etap 11a (ADR-030): zapis ustawień (<c>POST /api/server</c>) z portem listenera domyślnego, który koliduje z
    /// listenerem z bazy, jest odrzucany przed zapisem pliku ustawień.
    /// </summary>
    public class ServerSettingsListenerConflictTests
    {
        [Fact]
        public async Task UpdateServer_WithPortUsedByDbListener_IsRejected_BeforeSavingSettings()
        {
            int defaultPort = ListenerTestPorts.Free();
            var options = ListenerTestPorts.Options(defaultPort);
            var monitor = new TestOptionsMonitor<ServerOptions>(options);
            var store = new InMemoryListenerStore();
            await store.AddAsync(new Listener { Id = Guid.NewGuid(), Name = "Partner", Protocol = "SMTP", BindAddress = "127.0.0.1", Port = 2525 });
            var addresses = new FakeLocalAddresses();
            var manager = new ListenerManager(store, monitor, new ListenerValidator(addresses), addresses);

            var hosting = Substitute.For<IHostingEnvironmentHelper>();
            hosting.SettingsAreEditable.Returns(true);
            hosting.GetDefaultSettingsFilePath().Returns(_ => throw new InvalidOperationException("settings file must not be read"));
            var controller = new ServerController(Substitute.For<ISmtp4devServer>(), imapServer: null, pop3Server: null, monitor,
                new TestOptionsMonitor<RelayOptions>(new RelayOptions()), new TestOptionsMonitor<DesktopOptions>(new DesktopOptions()),
                CommandLineParser.TryParseCommandLine(Array.Empty<string>(), false), new CommandLineOptions(), hosting, manager);
            var admin = new AppUser { UserName = "admin", NormalizedUserName = "ADMIN", RoleId = Role.AdministratorId };
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = AppAuth.CreatePrincipal(admin) } };

            var update = controller.GetServer();
            update.Port = 2525;
            update.BindAddress = "127.0.0.1";

            var result = controller.UpdateServer(update);

            var bad = result.Should().BeOfType<BadRequestObjectResult>().Subject;
            bad.Value.Should().BeOfType<string>().Which.Should().Contain("Partner").And.Contain("2525");
        }
    }
}
