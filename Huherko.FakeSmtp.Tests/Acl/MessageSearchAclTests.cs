using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.ApiModel;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.DbModel.Projections;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Search;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>
    /// Etap 7 (ADR-024): wyszukiwanie strukturalne (Basic i Advanced) oraz liczniki na dwóch użytkownikach z różnymi
    /// regułami. Każde kryterium, które pasuje tylko do cudzej wiadomości, daje pusty wynik i <c>RowCount = 0</c>;
    /// stronicowanie i sortowanie obejmują wyłącznie zakres; liczniki nie liczą niczego spoza zakresu.
    /// </summary>
    public class MessageSearchAclTests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();
        private AppUser alice;
        private AppUser bob;
        private AppUser admin;

        public void Dispose() => world.Dispose();

        private static DateTime Utc(int day, int hour = 10) => new DateTime(2026, 11, day, hour, 0, 0, DateTimeKind.Utc);

        private async Task Seed()
        {
            alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            bob = world.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "bob@example.com"));
            admin = world.CreateUser("admin", Role.AdministratorId);

            await world.AddMessage(new TestMessageSpec
            {
                Subject = "alice-report",
                Recipients = new[] { "alice@example.com" },
                HeaderFrom = "Reporter <reports@alpha.example>",
                EnvelopeFrom = "reports@alpha.example",
                Cc = new[] { "Carol Cc <carol@cc.example>" },
                MessageId = "a1@alpha.example",
                ClientIp = "10.1.0.5",
                LocalAddress = "127.0.0.1",
                LocalPort = 2525,
                ReceivedDate = Utc(1),
                WithAttachment = true,
            });
            await world.AddMessage(new TestMessageSpec
            {
                Subject = "alice-note",
                Recipients = new[] { "alice@example.com" },
                HeaderFrom = "note@alpha.example",
                EnvelopeFrom = "note@alpha.example",
                ClientIp = "192.168.5.5",
                LocalAddress = "127.0.0.1",
                LocalPort = 2526,
                ReceivedDate = Utc(10),
                IsUnread = false,
            });
            await world.AddMessage(new TestMessageSpec
            {
                Subject = "bob-invoice",
                Recipients = new[] { "bob@example.com" },
                HeaderFrom = "Billing <billing@beta.example>",
                EnvelopeFrom = "bounce@beta.example",
                Cc = new[] { "dave@cc.example" },
                MessageId = "b1@beta.example",
                ClientIp = "10.2.0.7",
                LocalAddress = "127.0.0.1",
                LocalPort = 2527,
                ReceivedDate = Utc(5),
                WithAttachment = true,
            });
            await world.AddMessage(new TestMessageSpec
            {
                Subject = "bob-archived",
                Recipients = new[] { "bob@example.com" },
                Folder = "Archive",
                ReceivedDate = Utc(6),
            });
            await world.AddMessage(new TestMessageSpec
            {
                Subject = "bob-secret",
                Recipients = new[] { "bob@example.com" },
                Mailbox = "Secret",
                ReceivedDate = Utc(7),
            });
        }

        private static MessageSearchQuery Query(string field, string value)
        {
            var query = new MessageSearchQuery();
            PropertyInfo property = typeof(MessageSearchQuery).GetProperty(field, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            property.Should().NotBeNull(field);
            Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            object converted = type == typeof(DateTimeOffset) ? DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture)
                : type == typeof(bool) ? bool.Parse(value)
                : value;
            property.SetValue(query, converted);
            return query;
        }

        private async Task<PagedResult<MessageSummary>> Search(AppUser user, MessageSearchQuery query, string searchTerms = null,
            string mailboxName = "Default", string folderName = MailboxFolder.INBOX, string sortColumn = "receivedDate", bool descending = true,
            int page = 1, int pageSize = 50) =>
            await world.MessagesControllerFor(user).GetSummaries(searchTerms, mailboxName, folderName, sortColumn, descending, page, pageSize, query);

        private static string[] Subjects(PagedResult<MessageSummary> page) => page.Results.Select(r => r.Subject).OrderBy(s => s, StringComparer.Ordinal).ToArray();

        private static string[] Csv(string value) =>
            string.IsNullOrEmpty(value) ? Array.Empty<string>() : value.Split(',').OrderBy(s => s, StringComparer.Ordinal).ToArray();

        // --- Basic i Advanced Search: każde kryterium tylko w zakresie ---

        [Theory]
        // Basic
        [InlineData("from", "billing", "", "bob-invoice")]
        [InlineData("from", "REPORTS@alpha", "alice-report", "")]
        [InlineData("to", "bob@", "", "bob-invoice")]
        [InlineData("to", "alice@example.com", "alice-note,alice-report", "")]
        [InlineData("subject", "INVOICE", "", "bob-invoice")]
        [InlineData("subject", "alice-", "alice-note,alice-report", "")]
        [InlineData("messageId", "<b1@beta.example>", "", "bob-invoice")]
        [InlineData("messageId", "a1@alpha.example", "alice-report", "")]
        // Advanced
        [InlineData("cc", "dave", "", "bob-invoice")]
        [InlineData("cc", "carol cc", "alice-report", "")]
        [InlineData("receivedFrom", "2026-11-04T00:00:00Z", "alice-note", "bob-invoice")]
        [InlineData("receivedTo", "2026-11-04T00:00:00Z", "alice-report", "")]
        [InlineData("sourceIp", "10.2.0.7", "", "bob-invoice")]
        [InlineData("sourceIp", "10.0.0.0/8", "alice-report", "bob-invoice")]
        [InlineData("sourceIp", "192.168.5.5", "alice-note", "")]
        [InlineData("listener", "2527", "", "bob-invoice")]
        [InlineData("listener", "127.0.0.1:2525", "alice-report", "")]
        [InlineData("hasAttachments", "true", "alice-report", "bob-invoice")]
        [InlineData("hasAttachments", "false", "alice-note", "")]
        [InlineData("mailFrom", "bounce@beta", "", "bob-invoice")]
        [InlineData("mailFrom", "alpha.example", "alice-note,alice-report", "")]
        [InlineData("rcptTo", "bob@", "", "bob-invoice")]
        [InlineData("rcptTo", "ALICE", "alice-note,alice-report", "")]
        public async Task Criterion_ReturnsOnlyMessagesInUsersScope(string field, string value, string forAlice, string forBob)
        {
            await Seed();

            var aliceResult = await Search(alice, Query(field, value));
            Subjects(aliceResult).Should().Equal(Csv(forAlice));
            aliceResult.RowCount.Should().Be(Csv(forAlice).Length, "RowCount liczony po zakresie");

            var bobResult = await Search(bob, Query(field, value));
            Subjects(bobResult).Should().Equal(Csv(forBob));
            bobResult.RowCount.Should().Be(Csv(forBob).Length);

            var adminResult = await Search(admin, Query(field, value));
            Subjects(adminResult).Should().Equal(Csv(forAlice).Concat(Csv(forBob)).OrderBy(s => s, StringComparer.Ordinal).ToArray());
        }

        [Fact]
        public async Task DateRange_BothEnds_AreInclusive()
        {
            await Seed();
            var query = new MessageSearchQuery { ReceivedFrom = Utc(1), ReceivedTo = Utc(5) };
            Subjects(await Search(admin, query)).Should().Equal("alice-report", "bob-invoice");
            Subjects(await Search(alice, query)).Should().Equal("alice-report");
        }

        [Fact]
        public async Task Criteria_AreCombinedWithAnd_AndWithSearchTerms()
        {
            await Seed();
            var query = new MessageSearchQuery { From = "alpha.example", HasAttachments = false };
            Subjects(await Search(alice, query)).Should().Equal("alice-note");
            Subjects(await Search(alice, query, searchTerms: "report")).Should().BeEmpty();
            Subjects(await Search(alice, new MessageSearchQuery { From = "alpha.example" }, searchTerms: "report")).Should().Equal("alice-report");

            // Stare searchTerms bez kryteriów działa jak wcześniej, w zakresie.
            Subjects(await Search(alice, null, searchTerms: "invoice")).Should().BeEmpty();
            Subjects(await Search(bob, null, searchTerms: "invoice")).Should().Equal("bob-invoice");
        }

        [Fact]
        public async Task Search_InOtherMailboxOrFolder_DoesNotRevealMessages()
        {
            await Seed();
            var everything = new MessageSearchQuery { Subject = "bob-" };

            (await Search(alice, everything, mailboxName: "Secret")).RowCount.Should().Be(0);
            (await Search(alice, everything, folderName: "Archive")).RowCount.Should().Be(0);
            Subjects(await Search(bob, everything, mailboxName: "Secret")).Should().Equal("bob-secret");
            Subjects(await Search(bob, everything, folderName: "Archive")).Should().Equal("bob-archived");
        }

        [Fact]
        public async Task RcptTo_MatchesOnlyRecipientsDeliveredToThisCopy()
        {
            await Seed();
            await world.AddMessage(new TestMessageSpec
            {
                Subject = "alice-with-hidden-recipient",
                Recipients = new[] { "alice@example.com", "hidden@other.example" },
                DeliveredTo = new[] { "alice@example.com" },
                HeaderTo = new[] { "alice@example.com" },
            });

            Subjects(await Search(alice, new MessageSearchQuery { RcptTo = "hidden@" })).Should().BeEmpty(
                "wyszukiwanie nie może odpowiadać na pytanie o odbiorców spoza DeliveredTo (np. BCC)");
            Subjects(await Search(admin, new MessageSearchQuery { RcptTo = "hidden@" })).Should().BeEmpty();
            Subjects(await Search(alice, new MessageSearchQuery { RcptTo = "alice@" })).Should().Contain("alice-with-hidden-recipient");
        }

        [Fact]
        public async Task ValuesFlaggedAsDataGaps_AreNotMatched()
        {
            await Seed();
            await world.AddMessage(new TestMessageSpec
            {
                Subject = "alice-imported",
                Recipients = new[] { "alice@example.com" },
                EnvelopeFrom = "reconstructed@gap.example",
                HeaderFrom = "header@gap.example",
                ExtraGaps = MessageAclDataGaps.EnvelopeSender | MessageAclDataGaps.HeaderFrom,
            });

            (await Search(admin, new MessageSearchQuery { MailFrom = "gap.example" })).RowCount.Should().Be(0);
            // Wyświetlany nagłówek From nadal jest przeszukiwany (to tekst, który użytkownik i tak widzi).
            Subjects(await Search(alice, new MessageSearchQuery { From = "header@gap" })).Should().Equal("alice-imported");
            (await Search(admin, new MessageSearchQuery { SourceIp = "10.0.0.0/8", Subject = "imported" })).RowCount.Should().Be(0);
        }

        [Fact]
        public async Task SpecialCharacters_AreLiteral()
        {
            await Seed();
            (await Search(admin, new MessageSearchQuery { Subject = "%" })).RowCount.Should().Be(0);
            (await Search(admin, new MessageSearchQuery { Subject = "_" })).RowCount.Should().Be(0);
            (await Search(admin, new MessageSearchQuery { Subject = "' OR 1=1 --" })).RowCount.Should().Be(0);
        }

        [Fact]
        public async Task AllCriteriaTogether_AreTranslatedToSql()
        {
            await Seed();
            var query = new MessageSearchQuery
            {
                From = "reports", To = "alice", Subject = "report", MessageId = "a1@alpha.example", Cc = "carol",
                ReceivedFrom = Utc(1), ReceivedTo = Utc(2), SourceIp = "10.1.0.0/16", Listener = "127.0.0.1:2525",
                HasAttachments = true, MailFrom = "reports@", RcptTo = "alice@",
            };

            query.TryBuildPredicate(out var predicate, out var errors).Should().BeTrue();
            errors.Should().BeEmpty();
            await using var context = world.NewContext();
            var access = new MessageAccessService(context);
            var principal = await access.GetPrincipalAsync(alice.Id);
            IQueryable<DbModel.Message> sql = access.ApplyScope(context.Messages, principal).Where(predicate);
            sql.ToQueryString().Should().Contain("WHERE");
            sql.Count().Should().Be(1, "cały filtr wykonuje się w SQLite, bez ewaluacji po stronie klienta");

            Subjects(await Search(alice, query)).Should().Equal("alice-report");
            (await Search(bob, query)).RowCount.Should().Be(0);
        }

        // --- Stronicowanie i sortowanie ---

        [Theory]
        [InlineData("subject", false)]
        [InlineData("subject", true)]
        [InlineData("from", false)]
        [InlineData("to", true)]
        [InlineData("receivedDate", true)]
        [InlineData("receivedDate", false)]
        [InlineData("attachmentCount", true)]
        public async Task PagingAndSorting_CoverExactlyTheScope(string sortColumn, bool descending)
        {
            alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            bob = world.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, "bob@example.com"));
            var own = new HashSet<Guid>();
            for (int i = 0; i < 7; i++)
            {
                // Wiadomości boba przeplatają się z wiadomościami alice w każdej kolejności sortowania.
                own.Add(await world.AddMessage(new TestMessageSpec
                {
                    Subject = $"m{i * 2:00}", Recipients = new[] { "alice@example.com" }, HeaderFrom = $"f{i * 2:00}@x.example",
                    ReceivedDate = Utc(1 + i * 2), WithAttachment = i % 2 == 0,
                }));
                await world.AddMessage(new TestMessageSpec
                {
                    Subject = $"m{i * 2 + 1:00}", Recipients = new[] { "bob@example.com" }, HeaderFrom = $"f{i * 2 + 1:00}@x.example",
                    ReceivedDate = Utc(2 + i * 2), WithAttachment = i % 2 == 1,
                });
            }

            var seen = new List<MessageSummary>();
            for (int page = 1; page <= 3; page++)
            {
                var result = await Search(alice, new MessageSearchQuery { From = "x.example" }, sortColumn: sortColumn, descending: descending, page: page, pageSize: 3);
                result.RowCount.Should().Be(7);
                result.PageCount.Should().Be(3);
                result.Results.Count.Should().Be(page < 3 ? 3 : 1);
                seen.AddRange(result.Results);
            }

            seen.Select(s => s.Id).Should().OnlyHaveUniqueItems().And.BeEquivalentTo(own, "strony razem dają dokładnie zakres alice");
            var beyond = await Search(alice, null, sortColumn: sortColumn, descending: descending, page: 4, pageSize: 3);
            beyond.Results.Should().BeEmpty();
            beyond.RowCount.Should().Be(7);

            Func<MessageSummary, IComparable> key = sortColumn switch
            {
                "subject" => s => s.Subject,
                "from" => s => s.From,
                "to" => s => string.Join(",", s.To),
                "attachmentCount" => s => s.AttachmentCount,
                _ => s => s.ReceivedDate,
            };
            var keys = seen.Select(key).ToList();
            var sorted = descending ? keys.OrderByDescending(k => k).ToList() : keys.OrderBy(k => k).ToList();
            keys.Should().Equal(sorted);
        }

        // --- Walidacja ---

        [Theory]
        [InlineData("sourceIp", "999.1.1.1")]
        [InlineData("sourceIp", "10.0.0.5/8")]
        [InlineData("listener", "port-abc")]
        [InlineData("listener", "70000")]
        [InlineData("messageId", "<>")]
        public async Task InvalidCriterion_Throws400WithFieldName(string field, string value)
        {
            await Seed();
            var error = await Assert.ThrowsAsync<InvalidSearchQueryException>(() => Search(alice, Query(field, value)));
            error.Errors.Keys.Should().Equal(field);
        }

        [Fact]
        public async Task InvalidSortPagingAndRanges_Throw400()
        {
            await Seed();
            (await Assert.ThrowsAsync<InvalidSearchQueryException>(() => Search(alice, null, sortColumn: "BodyText"))).Errors.Keys.Should().Equal("sortColumn");
            (await Assert.ThrowsAsync<InvalidSearchQueryException>(() => Search(alice, null, sortColumn: "Subject desc, Id"))).Errors.Keys.Should().Equal("sortColumn");
            (await Assert.ThrowsAsync<InvalidSearchQueryException>(() => Search(alice, null, page: 0))).Errors.Keys.Should().Equal("page");
            (await Assert.ThrowsAsync<InvalidSearchQueryException>(() => Search(alice, null, pageSize: 0))).Errors.Keys.Should().Equal("pageSize");
            (await Assert.ThrowsAsync<InvalidSearchQueryException>(() => Search(alice, null, pageSize: 1001))).Errors.Keys.Should().Equal("pageSize");
            (await Assert.ThrowsAsync<InvalidSearchQueryException>(() => Search(alice, new MessageSearchQuery { Subject = new string('x', 501) }))).Errors.Keys.Should().Equal("subject");
            (await Assert.ThrowsAsync<InvalidSearchQueryException>(() => Search(alice, new MessageSearchQuery { ReceivedFrom = Utc(5), ReceivedTo = Utc(1) }))).Errors.Keys.Should().Equal("receivedTo");

            // Nazwy kolumn bez względu na wielkość liter, jak w upstreamie.
            (await Search(alice, null, sortColumn: "ReceivedDate")).RowCount.Should().Be(2);
        }

        [Fact]
        public void ExceptionFilter_ReturnsValidationProblem400()
        {
            var filter = new InvalidSearchQueryFilterAttribute();
            var actionContext = new ActionContext(new Microsoft.AspNetCore.Http.DefaultHttpContext(), new RouteData(), new ActionDescriptor());
            var context = new ExceptionContext(actionContext, new List<IFilterMetadata>())
            {
                Exception = new InvalidSearchQueryException(new Dictionary<string, string[]> { ["sourceIp"] = new[] { "bad" } }),
            };

            filter.OnException(context);

            context.ExceptionHandled.Should().BeTrue();
            var result = context.Result.Should().BeOfType<BadRequestObjectResult>().Subject;
            result.Value.Should().BeOfType<ValidationProblemDetails>().Which.Errors.Should().ContainKey("sourceIp");
        }

        // --- Liczniki ---

        private async Task<MailboxCountsProjection[]> Counts(AppUser user) => await world.MessagesControllerFor(user).GetCounts();

        [Fact]
        public async Task Counts_AreComputedOnlyInScope()
        {
            await Seed();

            var forAlice = await Counts(alice);
            forAlice.Select(m => m.Name).Should().Equal("Default");
            forAlice[0].Total.Should().Be(2);
            forAlice[0].Unread.Should().Be(1, "alice-note jest przeczytana; nieprzeczytane wiadomości boba się nie liczą");
            forAlice[0].Folders.Select(f => (f.Name, f.Total, f.Unread)).Should().Equal(("INBOX", 2, 1));

            var forBob = await Counts(bob);
            forBob.Select(m => m.Name).Should().Equal("Default", "Secret");
            forBob[0].Total.Should().Be(2);
            forBob[0].Unread.Should().Be(2);
            forBob[0].Folders.Select(f => (f.Name, f.Total, f.Unread)).Should().Equal(("INBOX", 1, 1), ("Archive", 1, 1));
            forBob[1].Folders.Select(f => (f.Name, f.Total, f.Unread)).Should().Equal(("INBOX", 1, 1));

            var forAdmin = await Counts(admin);
            forAdmin.Select(m => m.Name).Should().Equal("Default", "Secret");
            forAdmin[0].Total.Should().Be(4);
            forAdmin[0].Unread.Should().Be(3);
        }

        [Fact]
        public async Task Counts_MatchVisibleMailboxesAndFolders()
        {
            await Seed();
            foreach (var user in new[] { alice, bob, admin })
            {
                var counts = await Counts(user);
                var mailboxes = (await world.MailboxesControllerFor(user).GetAll()).Value.Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal);
                counts.Select(c => c.Name).Should().Equal(mailboxes, user.UserName);
                foreach (var mailbox in counts)
                {
                    mailbox.Folders.Select(f => f.Name).Should().Equal(await world.MessagesControllerFor(user).GetFolders(mailbox.Name), user.UserName);
                }
            }
        }

        [Fact]
        public async Task Counts_ForUserWithoutRules_DisabledAndAnonymous_AreEmpty()
        {
            await Seed();
            var noRules = world.CreateUser("norules");
            var disabled = world.CreateUser("disabled", enabled: false, rules: (AccessRuleType.RECIPIENT_EMAIL, "bob@example.com"));
            foreach (var user in new[] { noRules, disabled, null })
            {
                (await Counts(user)).Should().BeEmpty();
            }
        }

        [Fact]
        public async Task Counts_FollowMarkReadAndSharedMessages()
        {
            await Seed();
            Guid shared = await world.AddMessage(new TestMessageSpec { Subject = "shared", Recipients = new[] { "alice@example.com", "bob@example.com" } });

            (await Counts(alice))[0].Unread.Should().Be(2);
            (await Counts(bob))[0].Unread.Should().Be(3);

            await world.MessagesControllerFor(alice).MarkMessageRead(shared);

            (await Counts(alice))[0].Unread.Should().Be(1);
            (await Counts(bob))[0].Unread.Should().Be(2, "stan przeczytania jest indywidualny (ADR-058)");
            (await Counts(alice))[0].Total.Should().Be(3);
        }

        // --- Pole Cc ---

        [Fact]
        public async Task HeaderCc_IsStoredNormalizedForSearch()
        {
            await Seed();
            Guid id = await world.AddMessage(new TestMessageSpec
            {
                Subject = "idn",
                Recipients = new[] { "alice@example.com" },
                Cc = new[] { "Zoë Ünal <Zoe@XN--BCHER-KVA.example>", "plain@cc.example" },
            });

            world.Find(id).HeaderCc.Should().Be("zoë ünal <zoe@bücher.example>, <plain@cc.example>");
            Subjects(await Search(alice, new MessageSearchQuery { Cc = "ZOË" })).Should().Equal("idn");
            Subjects(await Search(alice, new MessageSearchQuery { Cc = "bücher" })).Should().Equal("idn");
        }
    }
}
