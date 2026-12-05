using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>
    /// Test architektoniczny ADR-005/ADR-023: kontrolery Web/API sięgają po wiadomości wyłącznie przez metody
    /// repozytorium <c>*InScope</c>. Metody bez principala (procesy wewnętrzne) i bezpośredni
    /// <c>DbContext.Messages</c> są w kontrolerach zakazane (wyjątek: dodanie wiadomości przy imporcie, tylko admin).
    /// </summary>
    public class ControllersUseOnlyScopedAccessTests
    {
        private static readonly Regex UnscopedRepositoryCall = new Regex(
            @"messagesRepository\s*\.\s*(GetAllMessages|GetMessages|GetMessageSummaries|TryGetMessageById|MarkMessageRead|MarkAllMessagesRead|DeleteMessage|DeleteAllMessages)\s*\(",
            RegexOptions.Compiled);

        private static readonly Regex DirectMessagesAccess = new Regex(@"\.\s*Messages\b(?!\s*\.\s*Add\s*\()", RegexOptions.Compiled);

        private static string ControllersDir()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "HuherkoFakeSmtp.sln")))
            {
                dir = dir.Parent;
            }

            Assert.NotNull(dir);
            return Path.Combine(dir.FullName, "Huherko.FakeSmtp", "Controllers");
        }

        private static string[] FileNames() =>
            Directory.GetFiles(ControllersDir(), "*.cs").Select(Path.GetFileName).OrderBy(f => f).ToArray();

        public static TheoryData<string> ControllerFiles()
        {
            var data = new TheoryData<string>();
            foreach (var file in FileNames())
            {
                data.Add(file);
            }

            return data;
        }

        [Theory]
        [MemberData(nameof(ControllerFiles))]
        public void Controller_DoesNotUseUnscopedMessageAccess(string fileName)
        {
            string source = File.ReadAllText(Path.Combine(ControllersDir(), fileName));
            // Komentarze XML/linii nie są kodem.
            string code = string.Join("\n", source.Split('\n').Where(l => !l.TrimStart().StartsWith("//")));

            UnscopedRepositoryCall.Matches(code).Select(m => m.Value).Should().BeEmpty();
            DirectMessagesAccess.Matches(code).Select(m => m.Value).Should().BeEmpty();
        }

        [Fact]
        public void ScanCoversMessageAndMailboxControllers()
        {
            FileNames().Should().Contain(new[] { "MessagesController.cs", "MailboxesController.cs" });
        }
    }
}
