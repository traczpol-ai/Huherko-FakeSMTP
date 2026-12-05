using System;
using System.IO;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    public class AdminBootstrapCliTests : IDisposable
    {
        private const string Password = AdminBootstrapServiceTests.GoodPassword;
        private readonly SqliteInMemory db = new SqliteInMemory();

        public void Dispose() => db.Dispose();

        private FakeSmtpDbContext NewContext() => new FakeSmtpDbContext(db.ContextOptions);

        private static AdminBootstrapService NewService(FakeSmtpDbContext context) =>
            new AdminBootstrapService(context, new AppPasswordHasher(), new PasswordPolicy());

        private async Task<(int exitCode, string output)> Run(string login, string stdin)
        {
            await using var context = NewContext();
            var output = new StringWriter();
            int code = await AdminBootstrapCli.RunAsync(NewService(context), login, new StringReader(stdin), output, readHiddenLine: null);
            return (code, output.ToString());
        }

        [Fact]
        public async Task RedirectedStdin_PasswordAndConfirmation_CreatesAdministrator()
        {
            var (code, output) = await Run("admin", Password + "\n" + Password + "\n");

            code.Should().Be(AdminBootstrapCli.ExitOk);
            output.Should().NotContain(Password, "hasło nie może trafić na wyjście");
            await using var context = NewContext();
            (await context.AppUsers.SingleAsync()).IsAdministrator.Should().BeTrue();
        }

        [Fact]
        public async Task SecondRun_IsRefusedWithClosedExitCode()
        {
            (await Run("admin", Password + "\n" + Password + "\n")).exitCode.Should().Be(AdminBootstrapCli.ExitOk);

            var (code, output) = await Run("admin2", Password + "\n" + Password + "\n");

            code.Should().Be(AdminBootstrapCli.ExitClosed);
            output.Should().Contain("zamknięty");
            await using var context = NewContext();
            (await context.AppUsers.CountAsync()).Should().Be(1);
        }

        [Fact]
        public async Task MissingConfirmationLine_IsRefused()
        {
            var (code, _) = await Run("admin", Password + "\n");

            code.Should().Be(AdminBootstrapCli.ExitInvalid);
            await using var context = NewContext();
            (await context.AppUsers.CountAsync()).Should().Be(0);
        }

        [Fact]
        public async Task WeakPassword_IsRefusedWithoutEchoingIt()
        {
            var (code, output) = await Run("admin", "password1234\npassword1234\n");

            code.Should().Be(AdminBootstrapCli.ExitInvalid);
            output.Should().NotContain("password1234");
        }

        [Fact]
        public async Task MissingLogin_IsUsageError()
        {
            var (code, _) = await Run(null, Password + "\n" + Password + "\n");
            code.Should().Be(AdminBootstrapCli.ExitUsage);
        }

        [Fact]
        public async Task InteractiveMode_UsesHiddenReaderNotStdin()
        {
            await using var context = NewContext();
            var answers = new System.Collections.Generic.Queue<string>(new[] { Password, Password });
            var output = new StringWriter();

            int code = await AdminBootstrapCli.RunAsync(NewService(context), "admin", new StringReader(string.Empty), output, answers.Dequeue);

            code.Should().Be(AdminBootstrapCli.ExitOk);
            output.ToString().Should().Contain("Confirm Password").And.NotContain(Password);
        }

        [Fact]
        public void CommandLineParser_AcceptsBootstrapArguments_ButNoPasswordArgument()
        {
            var map = CommandLineParser.TryParseCommandLine(new[] { "--bootstrap-admin", "--admin-user", "admin" }, false);
            map.Should().NotBeNull();

            Action withPassword = () => CommandLineParser.TryParseCommandLine(
                new[] { "--bootstrap-admin", "--admin-user", "admin", "--admin-password=secret" }, false);
            withPassword.Should().Throw<CommandLineOptionsException>();
        }
    }
}
