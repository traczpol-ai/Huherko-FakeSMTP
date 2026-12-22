using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Export;
using Huherko.FakeSmtp.Server.Imap;
using Huherko.FakeSmtp.Server.Relay;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Stage11
{
    /// <summary>Audit stage 11, the points that were left open at first (S11-024 to S11-033).</summary>
    public sealed class OpenPointsTests : IDisposable
    {
        private readonly string dir = Directory.CreateTempSubdirectory("fakesmtp-stage11-").FullName;

        public void Dispose() => Directory.Delete(dir, true);

        // ---- S11-024: which settings a request contains ----

        private static async Task<(bool Ok, ISet<string> Names, string BodyForTheBinder)> Supplied(string body)
        {
            var http = new DefaultHttpContext();
            http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
            string left = null;
            var context = new ResourceExecutingContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), new List<IFilterMetadata>(), new List<IValueProviderFactory>());
            await new SuppliedSettingsFilter().OnResourceExecutionAsync(context, async () =>
            {
                left = await new StreamReader(http.Request.Body).ReadToEndAsync();
                return null;
            });
            bool ok = SuppliedSettingsFilter.TryGetSupplied(http, out ISet<string> names);
            return (ok, names, left);
        }

        [Fact]
        public async Task SuppliedSettings_AreTheNamesInTheBody_WhichIsLeftForTheModelBinder()
        {
            var (ok, names, left) = await Supplied("""{ "port": 25, "HostName": null }""");

            ok.Should().BeTrue();
            names.Should().BeEquivalentTo("port", "HostName");
            names.Contains("Port").Should().BeTrue("the model binder ignores the case as well");
            left.Should().Be("""{ "port": 25, "HostName": null }""");
        }

        [Theory]
        [InlineData("")]
        [InlineData("[]")]
        [InlineData("{ bad")]
        [InlineData("null")]
        public async Task SuppliedSettings_OfAnInvalidBody_AreUnknown_SoNothingIsSaved(string body) =>
            (await Supplied(body)).Ok.Should().BeFalse();

        [Fact]
        public void SuppliedSettings_WithoutARequest_AreNotLimited()
        {
            SuppliedSettingsFilter.TryGetSupplied(null, out ISet<string> names).Should().BeTrue();
            names.Should().BeNull();
        }

        // ---- S11-025: the settings file ----

        [Fact]
        public void SettingsFile_IsReplaced_WithoutLeftovers_AndKeepsItsAccessMode()
        {
            string path = Path.Combine(dir, "appsettings.json");
            SettingsFileStore.Write(path, "first");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            SettingsFileStore.Write(path, "second");

            File.ReadAllText(path).Should().Be("second");
            Directory.GetFiles(dir).Should().Equal(path);
            if (!OperatingSystem.IsWindows())
            {
                File.GetUnixFileMode(path).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }

        [Fact]
        public void SettingsFile_IsNeverSeenHalfWritten()
        {
            string path = Path.Combine(dir, "appsettings.json");
            string[] versions = { new('a', 300_000), new('b', 300_000) };
            SettingsFileStore.Write(path, versions[0]);
            using var stop = new CancellationTokenSource();
            Task writer = Task.Run(() =>
            {
                for (int i = 0; !stop.IsCancellationRequested; i++)
                {
                    lock (SettingsFileStore.SyncRoot)
                    {
                        SettingsFileStore.Write(path, versions[i % 2]);
                    }
                }
            });
            try
            {
                for (int i = 0; i < 200; i++)
                {
                    using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                    versions.Should().Contain(reader.ReadToEnd());
                }
            }
            finally
            {
                stop.Cancel();
                writer.GetAwaiter().GetResult();
            }
        }

        [Fact]
        public void SettingsFile_BehindALink_LeavesTheLink()
        {
            Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a link needs a special right on Windows.");
            string real = Path.Combine(dir, "real.json");
            string link = Path.Combine(dir, "appsettings.json");
            File.WriteAllText(real, "old");
            File.CreateSymbolicLink(link, real);

            SettingsFileStore.Write(link, "new");

            File.ReadAllText(real).Should().Be("new");
            new FileInfo(link).LinkTarget.Should().Be(real);
        }

        [Fact]
        public void SettingsFile_WhichCannotBeReplaced_IsWrittenInPlace()
        {
            string path = Path.Combine(dir, "appsettings.json");
            File.WriteAllText(path, "old");
            Directory.CreateDirectory(path + ".tmp"); // the temporary file cannot be created

            SettingsFileStore.Write(path, "new");

            File.ReadAllText(path).Should().Be("new");
        }

        // ---- S11-028: cancelling an export at the moment it ends ----

        [Fact]
        public void CancellingAnExportThatHasJustEnded_IsNotAnError()
        {
            var queue = new ExportQueue();
            Guid id = Guid.NewGuid();
            CancellationTokenSource source = queue.Register(id, CancellationToken.None);
            queue.Cancel(id).Should().BeTrue();
            source.Dispose(); // the worker disposes it while the request still holds it

            queue.Cancel(id).Should().BeFalse();
            queue.Unregister(id);
            queue.Cancel(id).Should().BeFalse();
        }

        // ---- S11-029: IMAP command scope ----

        [Fact]
        public void ImapScope_IsClosed_WhenTheCommandCannotStart()
        {
            var scope = Substitute.For<IServiceScope>();
            var factory = Substitute.For<IServiceScopeFactory>();
            factory.CreateScope().Returns(scope);

            Action failing = () => ImapScopes.Open<object>(factory, _ => throw new InvalidOperationException("database is locked"));
            failing.Should().Throw<InvalidOperationException>().WithMessage("database is locked");
            scope.Received(1).Dispose();

            scope.ClearReceivedCalls();
            ImapScopes.Open(factory, s => s).Should().BeSameAs(scope);
            scope.DidNotReceive().Dispose();
        }

        // ---- S11-030: audit of "delete all" ----

        [Fact]
        public async Task DeleteAll_ReportsTheNumberOfDeletedMessages()
        {
            using var world = new AclWorld();
            var bob = world.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "bob@example.com"));
            foreach (string subject in new[] { "one", "two" })
            {
                await world.AddMessage(subject, new[] { "bob@example.com" });
            }

            await world.AddMessage("other", new[] { "alice@example.com" });
            var context = world.NewContext();
            var access = new MessageAccessService(context);
            var repository = new MessagesRepository(new ImmediateTaskQueue(), world.Sender, context, access);
            AccessPrincipal principal = await access.GetPrincipalAsync(bob.Id);

            (await repository.DeleteAllMessagesInScope("Default", principal)).Should().Be(2);
            (await repository.DeleteAllMessagesInScope("Default", principal)).Should().Be(0);
        }

        [Fact]
        public async Task DeleteAll_AuditsWhatWasDeleted_NotAnEarlierCount()
        {
            var repository = Substitute.For<IMessagesRepository>();
            repository.DeleteAllMessagesInScope("Default", Arg.Any<AccessPrincipal>()).Returns(7);
            using var world = new AclWorld();
            var controller = new MessagesController(repository, Substitute.For<IFakeSmtpServer>(), new MimeProcessingService(), TestAccess.Administrator, null, world.AuditLogFor())
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
            };

            await controller.DeleteAll("Default");

            world.AuditEvents().Single().DetailsJson.Should().Contain("\"messageCount\":7");
        }

        // ---- S11-031: a relay rule that points to this server ----

        [Fact]
        public void OwnListener_IsRecognisedByAddressNameAndPort()
        {
            const int port = 2525;
            var own = new IPEndPoint(IPAddress.Any, port);

            OwnListenerTarget.Matches(new[] { own }, "127.0.0.1", port).Should().BeTrue();
            OwnListenerTarget.Matches(new[] { own }, "localhost", port).Should().BeTrue();
            OwnListenerTarget.Matches(new[] { own }, "::ffff:127.0.0.1", port).Should().BeTrue();
            OwnListenerTarget.Matches(new[] { own }, "127.0.0.1", port + 1).Should().BeFalse();
            OwnListenerTarget.Matches(new[] { own }, "192.0.2.1", port).Should().BeFalse("another host may use the same port");
            OwnListenerTarget.Matches(new[] { own }, "", port).Should().BeFalse();
        }

        // ---- S11-032: --debugsettings ----

        [Theory]
        [InlineData("--relaypassword=abc", "--relaypassword=***")]
        [InlineData("--tlscertificatepassword:abc", "--tlscertificatepassword:***")]
        [InlineData("/relaypassword=a=b c", "/relaypassword=***")]
        [InlineData("--user=alice=abc", "--user=alice=***")]
        [InlineData("--ServerOptions:TlsCertificatePassword=abc", "--ServerOptions:TlsCertificatePassword=***")]
        [InlineData("--smtpport=25", "--smtpport=25")]
        [InlineData("--reset-admin-password", "--reset-admin-password")]
        [InlineData("", "")]
        public void DebugSettings_HidePasswordsInArguments(string argument, string expected) =>
            SettingsDebugRedactor.HideArgument(argument).Should().Be(expected);

        [Fact]
        public void DebugSettings_HidePasswordsInEverySection()
        {
            string text = SettingsDebugRedactor.Serialize(new SettingsDebugInfo
            {
                CmdLineArgs = new[] { "--relaypassword=secret-1" },
                Sources = new[] { new SettingsSourceDebugInfo { ServerOptions = new ServerOptionsSource { TlsCertificatePassword = "secret-2", HostName = "mail.example.test" } } },
                Result = new SettingsResultDebugInfo
                {
                    ServerOptions = new ServerOptions { Users = new[] { new UserOptions { Username = "alice", Password = "secret-3" } } },
                    RelayOption = new RelayOptions { Password = "secret-4", Login = "relay-login" },
                },
            });

            text.Should().NotContain("secret-").And.Contain("***").And.Contain("mail.example.test").And.Contain("alice").And.Contain("relay-login");
        }

        // ---- S11-033: language of the messages ----

        [Fact]
        public void ServerMessages_AreInEnglish()
        {
            string source = FindFolder("Huherko.FakeSmtp");
            var polish = new Regex(@"[ąćęłńśźż]|\b(nie|jest|brak|albo|oraz|podaj|wymagan\w*|nieznan\w*|dozwolon\w*|niepoprawn\w*|utworz\w*|utworzon\w*|zmienion\w*|rozmiar|strony|pola|od|przez|tylko)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var found = new List<string>();
            foreach (string file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(source, file).Replace('\\', '/');
                // The descriptions of the two roles are data written by an earlier migration.
                if (Regex.IsMatch(relative, "(^|/)(bin|obj|Migrations|node_modules)/") || relative == "Data/IdentityModelConfiguration.cs")
                {
                    continue;
                }

                foreach (string line in File.ReadLines(file).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)))
                {
                    string code = Regex.Replace(line, @"\s//\s.*$", string.Empty);
                    found.AddRange(Regex.Matches(code, "\"((?:[^\"\\\\]|\\\\.)*)\"").Where(m => polish.IsMatch(m.Groups[1].Value)).Select(m => relative + ": " + m.Value));
                }
            }

            found.Should().BeEmpty();
        }

        private static string FindFolder(string name)
        {
            for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
            {
                string candidate = Path.Combine(folder.FullName, name, "Startup.cs");
                if (File.Exists(candidate))
                {
                    return Path.GetDirectoryName(candidate);
                }
            }

            throw new DirectoryNotFoundException(name);
        }
    }
}
