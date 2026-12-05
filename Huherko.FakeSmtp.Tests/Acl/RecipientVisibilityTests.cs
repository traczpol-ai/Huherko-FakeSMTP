using System;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using AwesomeAssertions;
using MailKit;
using MailKit.Search;
using Huherko.FakeSmtp.ApiModel;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Search;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>
    /// O1 (ADR-037): widoczność odbiorców z koperty SMTP. Jedna transakcja: nagłówek To = bob, Cc = dave, koperta =
    /// bob, alice, dave i carol (BCC). User alice (reguła RECIPIENT_EMAIL alice) bez uprawnienia widzi tylko bob,
    /// dave (nagłówki) i siebie; carol jest ukryta w liście, widoku, wyszukiwaniu i sortowaniu. Administrator i User
    /// z <c>CanViewAllRecipients</c> widzą wszystkich.
    /// </summary>
    public class RecipientVisibilityTests : IDisposable
    {
        private const string Hidden = "carol@hidden.example";
        private readonly AclWorld world = new AclWorld();
        private readonly AppUser alice;
        private readonly AppUser admin;
        private Guid id;

        public RecipientVisibilityTests()
        {
            alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "Alice@Example.com"));
            admin = world.CreateUser("admin", Role.AdministratorId);
        }

        public void Dispose() => world.Dispose();

        private async Task Seed()
        {
            id = await world.AddMessage(new TestMessageSpec
            {
                Subject = "bcc",
                Recipients = new[] { "bob@example.com", "alice@example.com", "dave@example.com", Hidden },
                HeaderTo = new[] { "bob@example.com" },
                Cc = new[] { "Dave <dave@example.com>" },
            });
        }

        private async Task<PagedResult<Huherko.FakeSmtp.ApiModel.MessageSummary>> List(AppUser user, MessageSearchQuery query = null, string searchTerms = null, string sort = "receivedDate") =>
            await world.MessagesControllerFor(user).GetSummaries(searchTerms, sortColumn: sort, pageSize: 10, search: query);

        [Fact]
        public async Task User_WithoutPermission_DoesNotSeeBccInListOrMessage()
        {
            await Seed();

            var summary = (await List(alice)).Results.Single();
            summary.To.Should().BeEquivalentTo("bob@example.com", "alice@example.com", "dave@example.com");
            summary.DeliveredTo.Should().NotContain(Hidden);

            var fresh = await world.MessagesControllerFor(alice).GetNewSummaries(null);
            fresh.Single().To.Should().NotContain(Hidden);

            var message = await world.MessagesControllerFor(alice).GetMessage(id);
            message.Bcc.Should().Equal("alice@example.com");
            message.DeliveredTo.Should().NotContain(Hidden);
            JsonSerializer.Serialize(message.To.Concat(message.Cc).Concat(message.Bcc).Concat(message.DeliveredTo))
                .Should().NotContain("carol");
        }

        [Fact]
        public async Task Administrator_SeesAllEnvelopeRecipients()
        {
            await Seed();

            (await List(admin)).Results.Single().To.Should().Contain(Hidden);
            var message = await world.MessagesControllerFor(admin).GetMessage(id);
            message.Bcc.Should().BeEquivalentTo("alice@example.com", Hidden);
        }

        [Fact]
        public async Task User_WithPermissionGrantedByAdmin_SeesAllEnvelopeRecipients()
        {
            await Seed();
            world.UpdateUser(alice.Id, u => u.CanViewAllRecipients = true);

            (await List(alice)).Results.Single().To.Should().Contain(Hidden);
            (await world.MessagesControllerFor(alice).GetMessage(id)).Bcc.Should().Contain(Hidden);
            (await List(alice, new MessageSearchQuery { RcptTo = "carol" })).RowCount.Should().Be(1);
        }

        [Theory]
        [InlineData("to")]
        [InlineData("rcptTo")]
        [InlineData("text")]
        public async Task User_WithoutPermission_CannotProbeHiddenRecipientBySearch(string kind)
        {
            await Seed();

            async Task<int> Count(AppUser user, string term) => kind switch
            {
                "to" => (await List(user, new MessageSearchQuery { To = term })).RowCount,
                "rcptTo" => (await List(user, new MessageSearchQuery { RcptTo = term })).RowCount,
                _ => (await List(user, searchTerms: term)).RowCount,
            };

            (await Count(alice, "carol")).Should().Be(0, "ukryty adresat nie może być wykrywalny wyszukiwaniem");
            (await Count(alice, "hidden.example")).Should().Be(0);
            (await Count(alice, "alice")).Should().Be(1, "własny adres jest widoczny");
            (await Count(alice, "bob")).Should().Be(kind == "rcptTo" ? 1 : 1, "adres z nagłówka To jest widoczny");
            (await Count(admin, "carol")).Should().Be(1);
        }

        [Theory]
        [InlineData("to")]
        [InlineData("deliveredTo")]
        public async Task User_WithoutPermission_SortByRecipientColumns_Works(string column)
        {
            await Seed();
            await world.AddMessage(new TestMessageSpec { Subject = "second", Recipients = new[] { "alice@example.com" } });

            var result = await List(alice, sort: column);
            result.RowCount.Should().Be(2);
            result.Results.SelectMany(r => r.To).Should().NotContain(Hidden);
        }

        [Fact]
        public async Task Imap_AndPop3_ReturnMessageWithoutEnvelopeRecipients()
        {
            using var imap = new ImapAclHarness();
            using var pop3 = new Pop3AclHarness(sharedWorld: imap.World);
            var user = imap.World.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            const string password = "Imap-Haslo-Zielone-2026";
            imap.World.SetPassword(user.Id, password);
            await imap.World.AddMessage(new TestMessageSpec
            {
                Subject = "bcc",
                Recipients = new[] { "bob@example.com", "alice@example.com", Hidden },
                HeaderTo = new[] { "bob@example.com" },
            });

            using (var client = imap.Login("alice", password))
            {
                client.Inbox.Open(FolderAccess.ReadOnly);
                var uids = client.Inbox.Search(SearchQuery.All);
                var summary = client.Inbox.Fetch(uids, MessageSummaryItems.Envelope).Single();
                summary.Envelope.To.Mailboxes.Concat(summary.Envelope.Cc.Mailboxes).Concat(summary.Envelope.Bcc.Mailboxes)
                    .Select(m => m.Address).Should().NotContain(Hidden);
                client.Inbox.GetMessage(uids[0]).ToString().Should().NotContain("carol");
            }

            using (var client = pop3.Login("alice", password))
            {
                client.GetMessage(0).ToString().Should().NotContain("carol");
            }
        }

        [Fact]
        public async Task HeaderRecipients_AreStoredNormalized_AndBackfilledForOldRows()
        {
            await Seed();
            world.Find(id).HeaderRecipients.Should().Be(",bob@example.com,dave@example.com,");

            using (var context = world.NewContext())
            {
                var row = context.Messages.Single(m => m.Id == id);
                row.HeaderRecipients = null;
                context.SaveChanges();
            }

            // Przed backfillem User widzi tylko własny adres (bezpieczna wartość domyślna).
            (await List(alice)).Results.Single().To.Should().Equal("alice@example.com");

            using (var context = world.NewContext())
            {
                HeaderRecipientsBackfill.Run(context).Should().Be(1);
                HeaderRecipientsBackfill.Run(context).Should().Be(0);
            }

            world.Find(id).HeaderRecipients.Should().Be(",bob@example.com,dave@example.com,");
        }

        [Fact]
        public void Principal_OwnRecipientAddresses_CollectsNormalizedRecipientRulesFromNestedGroups()
        {
            var principal = AccessPrincipal.User(Guid.NewGuid(), new[]
            {
                new AccessRuleGroupSnapshot(AccessRuleGroupOperator.Or,
                    new[] { new AccessRuleSnapshot(AccessRuleType.RECIPIENT_EMAIL, "  Alice@Example.COM ") },
                    new[]
                    {
                        new AccessRuleGroupSnapshot(AccessRuleGroupOperator.And,
                            new[]
                            {
                                new AccessRuleSnapshot(AccessRuleType.RECIPIENT_EMAIL, "ops@example.com"),
                                new AccessRuleSnapshot(AccessRuleType.SENDER_DOMAIN, "example.com"),
                            },
                            Array.Empty<AccessRuleGroupSnapshot>()),
                    }),
            });

            principal.OwnRecipientAddresses.Should().BeEquivalentTo("alice@example.com", "ops@example.com");
            principal.CanViewAllRecipients.Should().BeFalse();
            principal.WithAllRecipientsVisible().CanViewAllRecipients.Should().BeTrue();
            AccessPrincipal.Administrator(Guid.NewGuid()).CanViewAllRecipients.Should().BeTrue();
        }

        [Fact]
        public async Task GrantingPermission_IsAudited_AndRevokesSessions()
        {
            var http = AclWorld.HttpContextFor(admin);
            http.Connection.RemoteIpAddress = IPAddress.Loopback;
            using (var context = world.NewContext())
            {
                var stampBefore = context.AppUsers.Single(u => u.Id == alice.Id).SecurityStamp;
                var service = new UserAdministrationService(context, new AppPasswordHasher(), new PasswordPolicy(), null, null, world.AuditLogFor(http));
                var result = await service.UpdateAsync(admin.Id, alice.Id, new UpdateUserCommand { CanViewAllRecipients = true });
                result.Succeeded.Should().BeTrue();
                result.SessionsRevoked.Should().BeTrue();
                result.User.CanViewAllRecipients.Should().BeTrue();
                context.AppUsers.Single(u => u.Id == alice.Id).SecurityStamp.Should().NotBe(stampBefore);
            }

            var update = world.AuditEvents().Single(e => e.Action == AuditActions.UserUpdated);
            var details = JsonDocument.Parse(update.DetailsJson).RootElement;
            details.GetProperty("changedFields").EnumerateArray().Select(x => x.GetString()).Should().Equal("CanViewAllRecipients");
            details.GetProperty("canViewAllRecipients").GetBoolean().Should().BeTrue();
        }
    }
}
