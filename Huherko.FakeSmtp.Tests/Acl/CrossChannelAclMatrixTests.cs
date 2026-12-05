using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Pop3;
using MailKit.Search;
using MailKit.Security;
using Microsoft.AspNetCore.SignalR;
using NSubstitute;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>
    /// Etap 15 (ADR-035): test przekrojowy. Jeden świat (jedna baza), po jednym użytkowniku na każdy typ reguły ACL,
    /// użytkownik bez reguł, konto wyłączone i administrator. Oczekiwany zakres jest wpisany ręcznie w tabeli
    /// <see cref="Expected"/> i każdy kanał musi pokazać dokładnie ten zbiór: Web API (lista), IMAP (MailKit),
    /// POP3 (MailKit) i SignalR (adresaci zdarzenia o wiadomości). Do tego IDOR: każda wiadomość spoza zakresu
    /// na każdym endpoincie <c>{id}</c> daje tę samą odpowiedź co nieistniejąca i niczego nie zmienia.
    /// Kanały mają też własne, szczegółowe testy (MessageAccessControllerTests, ImapAclTests, Pop3AclTests,
    /// SignalRPerUserMessageEventsTests); ten test pilnuje, żeby nie rozjechały się między sobą.
    /// </summary>
    public class CrossChannelAclMatrixTests : IDisposable
    {
        private const string Password = "Macierz-Acl-Haslo-2026";

        private readonly ImapAclHarness imap;
        private readonly Pop3AclHarness pop3;
        private readonly Dictionary<string, AppUser> users = new();
        private readonly Dictionary<string, Guid> messages = new();

        /// <summary>Oczekiwany zakres każdego użytkownika (tematy wiadomości). Administrator widzi wszystko.</summary>
        private static readonly Dictionary<string, string[]> Expected = new()
        {
            ["alice"] = new[] { "m-alice", "m-bcc-alice" },
            ["combo"] = new[] { "m-ceo", "m-ip", "m-robot" },
            ["robot"] = new[] { "m-robot" },
            ["ceo"] = new[] { "m-ceo" },
            ["shop"] = new[] { "m-shop-envelope", "m-shop-header" },
            ["ip"] = new[] { "m-ip" },
            ["subnet"] = new[] { "m-subnet" },
            ["listener"] = new[] { "m-listener" },
            ["norules"] = Array.Empty<string>(),
        };

        private static readonly string[] AllSubjects =
        {
            "m-alice", "m-bcc-alice", "m-ceo", "m-ip", "m-listener", "m-nobody", "m-robot", "m-shop-envelope",
            "m-shop-header", "m-subnet", "m-subnet-outside",
        };

        public CrossChannelAclMatrixTests()
        {
            imap = new ImapAclHarness();
            pop3 = new Pop3AclHarness(sharedWorld: imap.World);
        }

        public void Dispose()
        {
            pop3.Dispose();
            imap.Dispose();
        }

        private AclWorld World => imap.World;

        private async Task Seed()
        {
            AddUser("alice", (AccessRuleType.RECIPIENT_EMAIL, "alice@corp.example"));
            // Kilka reguł w jednej grupie = OR (ADR-006, v1 edytora UI).
            AddUser("combo", (AccessRuleType.RECIPIENT_EMAIL, "ops@corp.example"), (AccessRuleType.HEADER_FROM, "ceo@corp.example"),
                (AccessRuleType.SOURCE_IP, "192.0.2.10"));
            AddUser("robot", (AccessRuleType.ENVELOPE_SENDER, "robot@build.example"));
            AddUser("ceo", (AccessRuleType.HEADER_FROM, "ceo@corp.example"));
            AddUser("shop", (AccessRuleType.SENDER_DOMAIN, "shop.example"));
            AddUser("ip", (AccessRuleType.SOURCE_IP, "192.0.2.10"));
            AddUser("subnet", (AccessRuleType.SOURCE_IP_SUBNET, "10.20.0.0/16"));
            AddUser("listener", (AccessRuleType.SMTP_LISTENER, "2526"));
            AddUser("norules");
            AddUser("disabled", (AccessRuleType.RECIPIENT_EMAIL, "alice@corp.example"));
            World.SetEnabled(users["disabled"].Id, false);
            users["admin"] = World.CreateUser("admin", Role.AdministratorId);
            World.SetPassword(users["admin"].Id, Password);

            await Add(new TestMessageSpec { Subject = "m-alice", Recipients = new[] { "alice@corp.example" } });
            // alice jest tylko w kopercie (BCC), nagłówek To wskazuje boba.
            await Add(new TestMessageSpec
            {
                Subject = "m-bcc-alice",
                Recipients = new[] { "bob@partner.example", "alice@corp.example" },
                HeaderTo = new[] { "bob@partner.example" },
            });
            await Add(new TestMessageSpec
            {
                Subject = "m-robot", Recipients = new[] { "ops@corp.example" }, EnvelopeFrom = "robot@build.example",
                HeaderFrom = "noreply@other.example",
            });
            await Add(new TestMessageSpec
            {
                Subject = "m-ceo", Recipients = new[] { "staff@corp.example" }, EnvelopeFrom = "bounce@mailer.example",
                HeaderFrom = "ceo@corp.example",
            });
            await Add(new TestMessageSpec
            {
                Subject = "m-shop-envelope", Recipients = new[] { "x@else.example" }, EnvelopeFrom = "orders@shop.example",
                HeaderFrom = "info@other.example",
            });
            await Add(new TestMessageSpec
            {
                Subject = "m-shop-header", Recipients = new[] { "x@else.example" }, EnvelopeFrom = "x@bulk.example",
                HeaderFrom = "news@shop.example",
            });
            await Add(new TestMessageSpec { Subject = "m-ip", Recipients = new[] { "x@else.example" }, ClientIp = "192.0.2.10" });
            await Add(new TestMessageSpec { Subject = "m-subnet", Recipients = new[] { "x@else.example" }, ClientIp = "10.20.5.6" });
            await Add(new TestMessageSpec { Subject = "m-subnet-outside", Recipients = new[] { "x@else.example" }, ClientIp = "10.21.0.1" });
            await Add(new TestMessageSpec
            {
                Subject = "m-listener", Recipients = new[] { "x@else.example" }, LocalAddress = "127.0.0.1", LocalPort = 2526,
            });
            await Add(new TestMessageSpec { Subject = "m-nobody", Recipients = new[] { "carol@else.example" } });
        }

        private void AddUser(string name, params (AccessRuleType Type, string Value)[] rules)
        {
            users[name] = World.CreateUser(name, rules: rules);
            World.SetPassword(users[name].Id, Password);
        }

        private async Task Add(TestMessageSpec spec) => messages[spec.Subject] = await World.AddMessage(spec);

        private string[] ExpectedFor(string user) =>
            user == "admin" ? AllSubjects : Expected[user].OrderBy(s => s, StringComparer.Ordinal).ToArray();

        public static IEnumerable<object[]> ScopedUsers =>
            Expected.Keys.Concat(new[] { "admin" }).Select(u => new object[] { u });

        private static string[] Sorted(IEnumerable<string> subjects) => subjects.OrderBy(s => s, StringComparer.Ordinal).ToArray();

        // ---------------- ten sam zakres w każdym kanale ----------------

        [Theory]
        [MemberData(nameof(ScopedUsers))]
        public async Task EveryChannel_ShowsExactlyTheExpectedScope(string user)
        {
            await Seed();
            string[] expected = ExpectedFor(user);

            var web = await World.MessagesControllerFor(users[user]).GetSummaries(null, pageSize: 100);
            Sorted(web.Results.Select(r => r.Subject)).Should().Equal(expected, "Web API dla {0}", user);
            web.RowCount.Should().Be(expected.Length);

            using (ImapClient client = imap.Login(user, Password))
            {
                IMailFolder inbox = client.Inbox;
                inbox.Open(FolderAccess.ReadOnly);
                var uids = inbox.Search(SearchQuery.All);
                string[] imapSubjects = uids.Count == 0
                    ? Array.Empty<string>()
                    : inbox.Fetch(uids, MessageSummaryItems.Envelope).Select(m => m.Envelope.Subject).ToArray();
                Sorted(imapSubjects).Should().Equal(expected, "IMAP dla {0}", user);
            }

            using (Pop3Client client = pop3.Login(user, Password))
            {
                string[] popSubjects = Enumerable.Range(0, client.Count).Select(i => client.GetMessage(i).Subject).ToArray();
                Sorted(popSubjects).Should().Equal(expected, "POP3 dla {0}", user);
            }
        }

        [Fact]
        public async Task SignalR_EventAboutEachMessage_GoesExactlyToUsersWhoseScopeContainsIt()
        {
            await Seed();
            var registry = new ConnectedUsersRegistry();
            foreach (var (name, u) in users)
            {
                registry.Add("c-" + name, u.Id);
            }

            var hub = Substitute.For<IHubContext<NotificationsHub>>();
            var sender = new NotificationsSender(hub, registry);

            foreach (string subject in AllSubjects)
            {
                var audience = await sender.GetAudienceAsync(World.NewContext(), new[] { messages[subject] });
                string[] expectedNames = Expected.Where(e => e.Value.Contains(subject)).Select(e => e.Key)
                    .Append("admin").OrderBy(n => n, StringComparer.Ordinal).ToArray();
                Sorted(audience.Select(id => users.Single(u => u.Value.Id == id).Key))
                    .Should().Equal(expectedNames, "adresaci zdarzenia o {0}", subject);
            }
        }

        [Fact]
        public async Task DisabledAccount_IsRejectedEverywhere()
        {
            await Seed();

            var web = await World.MessagesControllerFor(users["disabled"]).GetSummaries(null, pageSize: 100);
            web.Results.Should().BeEmpty();

            using (var client = imap.Connect())
            {
                Assert.Throws<AuthenticationException>(() => client.Authenticate("disabled", Password));
            }

            using (var client = pop3.Connect())
            {
                Assert.Throws<AuthenticationException>(() => client.Authenticate("disabled", Password));
            }

            var registry = new ConnectedUsersRegistry();
            registry.Add("c-disabled", users["disabled"].Id);
            var sender = new NotificationsSender(Substitute.For<IHubContext<NotificationsHub>>(), registry);
            (await sender.GetAudienceAsync(World.NewContext(), new[] { messages["m-alice"] })).Should().BeEmpty();
        }

        // ---------------- IDOR: każda wiadomość spoza zakresu, każdy endpoint ----------------

        public static IEnumerable<object[]> IdorEndpoints => new[]
        {
            "Get", "Raw", "Source", "Download", "PlainText", "Html", "MarkRead", "Delete",
        }.Select(e => new object[] { e });

        private static async Task<object> Call(Huherko.FakeSmtp.Controllers.MessagesController c, string endpoint, Guid id) => endpoint switch
        {
            "Get" => await c.GetMessage(id),
            "Raw" => await c.GetMessageSourceRaw(id),
            "Source" => await c.GetMessageSource(id),
            "Download" => await c.DownloadMessage(id),
            "PlainText" => await c.GetMessagePlainText(id),
            "Html" => await c.GetMessageHtml(id),
            "MarkRead" => await c.MarkMessageRead(id),
            "Delete" => await c.Delete(id),
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint)),
        };

        [Theory]
        [MemberData(nameof(IdorEndpoints))]
        public async Task Idor_EveryOutOfScopeMessage_LooksMissing_AndStaysUnchanged(string endpoint)
        {
            await Seed();
            int checkedPairs = 0;
            foreach (string user in Expected.Keys)
            {
                foreach (string subject in AllSubjects.Except(Expected[user]))
                {
                    Guid id = messages[subject];
                    var ex = await Assert.ThrowsAsync<FileNotFoundException>(() => Call(World.MessagesControllerFor(users[user]), endpoint, id));
                    ex.Message.Should().Be($"Message with id {id} was not found.", "{0} → {1} przez {2}", user, subject, endpoint);
                    checkedPairs++;
                }
            }

            checkedPairs.Should().BeGreaterThan(80);
            foreach (string subject in AllSubjects)
            {
                var row = World.Find(messages[subject]);
                row.Should().NotBeNull("wiadomość {0} nie mogła zostać usunięta przez IDOR", subject);
                row.IsUnread.Should().BeTrue("wiadomość {0} nie mogła zostać oznaczona przez IDOR", subject);
            }
        }

        [Fact]
        public async Task Idor_ImapFetchAndPop3Retr_CannotReachBeyondTheScope()
        {
            await Seed();

            // IMAP: UID spoza widoku sesji nie zwraca nic (także zgadnięte UID-y innych wiadomości).
            long maxUid = AllSubjects.Select(s => World.Find(messages[s]).ImapUid).Max();
            using (var raw = imap.Raw())
            {
                raw.Command("a1 LOGIN alice " + Password).Should().StartWith("a1 OK");
                raw.Command("a2 SELECT INBOX").Should().StartWith("a2 OK");
                var lines = raw.Send($"a3 UID FETCH 1:{maxUid + 5} (BODY.PEEK[HEADER.FIELDS (SUBJECT)])");
                lines.Last().Should().StartWith("a3 OK");
                string all = string.Join("\n", lines);
                foreach (string subject in AllSubjects.Except(Expected["alice"]))
                {
                    all.Should().NotContain(subject + "\r").And.NotContain(subject + "\n");
                }
            }

            // POP3: numery wiadomości są tylko z widoku; numer poza widokiem = -ERR.
            using (var raw = pop3.Raw())
            {
                raw.Login("alice", Password).Should().BeTrue();
                raw.Command("STAT").Should().StartWith("+OK 2 ");
                raw.Command("RETR 3").Should().StartWith("-ERR");
                raw.Command("TOP 11 0").Should().StartWith("-ERR");
            }
        }
    }
}
