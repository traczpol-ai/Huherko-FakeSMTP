using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using MimeKit;
using NSubstitute;
using Huherko.FakeSmtp.ApiModel;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Relay;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;
using Message = Huherko.FakeSmtp.DbModel.Message;

namespace Huherko.FakeSmtp.Tests.Controllers
{
    /// <summary>
    /// ADR-049: hurtowe usuwanie i relay zaznaczonych wiadomości. Każdy identyfikator przechodzi przez zakres ACL
    /// (wiadomość cudza = jak nieistniejąca), usuwanie wymaga uprawnienia nadanego przez administratora
    /// (polityka sprawdzana w WebAuthorizationTests), relay idzie przez reguły relay jak pojedynczy relay.
    /// </summary>
    public class BulkMessageOperationsTests : IDisposable
    {
        private readonly AclWorld world = new();
        private AppUser alice;
        private AppUser admin;
        private Guid aliceOne;
        private Guid aliceTwo;
        private Guid bobs;

        public void Dispose() => world.Dispose();

        private async Task Seed()
        {
            alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            admin = world.CreateUser("admin", Role.AdministratorId);
            aliceOne = await world.AddMessage("alice-1", new[] { "alice@example.com" });
            aliceTwo = await world.AddMessage("alice-2", new[] { "alice@example.com" });
            bobs = await world.AddMessage("bob-1", new[] { "bob@example.com" });
        }

        [Fact]
        public async Task BulkDelete_DeletesOnlyMessagesInScope_OthersReportedAsNotFound()
        {
            await Seed();
            Guid missing = Guid.NewGuid();

            var result = await world.MessagesControllerFor(alice).BulkDelete(new BulkMessageRequest { Ids = new[] { aliceOne, bobs, aliceTwo, missing, aliceOne } });

            var body = result.Result.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeOfType<BulkDeleteResult>().Which;
            body.Deleted.Should().BeEquivalentTo(new[] { aliceOne, aliceTwo });
            body.NotFound.Should().BeEquivalentTo(new[] { bobs, missing }, "cudza wiadomość wygląda jak nieistniejąca (ADR-005)");
            world.Find(aliceOne).Should().BeNull();
            world.Find(aliceTwo).Should().BeNull();
            world.Find(bobs).Should().NotBeNull("wiadomość spoza zakresu zostaje");

            world.AuditEvents().Where(e => e.Action == Huherko.FakeSmtp.Server.Audit.AuditActions.MessageDeleted)
                .Should().HaveCount(2, "audyt dla każdej usuniętej wiadomości");
        }

        [Fact]
        public async Task BulkMarkRead_MarksOnlySelectedMessagesInScope()
        {
            await Seed();
            world.IsUnreadFor(aliceOne, alice).Should().BeTrue();
            world.IsUnreadFor(aliceTwo, alice).Should().BeTrue();

            var result = await world.MessagesControllerFor(alice).BulkMarkRead(new BulkMarkReadRequest { Ids = new[] { aliceOne, bobs } });

            var body = result.Result.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeOfType<BulkMarkReadResult>().Which;
            body.Updated.Should().BeEquivalentTo(new[] { aliceOne });
            body.NotFound.Should().BeEquivalentTo(new[] { bobs }, "wiadomość spoza zakresu nie jest zmieniana");
            world.IsUnreadFor(aliceOne, alice).Should().BeFalse();
            world.IsUnreadFor(aliceTwo, alice).Should().BeTrue("niezaznaczona wiadomość zostaje nieprzeczytana");
            world.Find(bobs).IsUnread.Should().BeTrue();
        }

        [Fact]
        public async Task BulkMarkRead_ReadFalse_MarksSelectedAsUnread()
        {
            await Seed();
            await world.MessagesControllerFor(alice).BulkMarkRead(new BulkMarkReadRequest { Ids = new[] { aliceOne, aliceTwo } });

            await world.MessagesControllerFor(alice).BulkMarkRead(new BulkMarkReadRequest { Ids = new[] { aliceTwo }, Read = false });

            world.IsUnreadFor(aliceOne, alice).Should().BeFalse();
            world.IsUnreadFor(aliceTwo, alice).Should().BeTrue();
        }

        [Fact]
        public async Task BulkDelete_Administrator_DeletesAnyMessage()
        {
            await Seed();

            var result = await world.MessagesControllerFor(admin).BulkDelete(new BulkMessageRequest { Ids = new[] { aliceOne, bobs } });

            result.Result.Should().BeOfType<OkObjectResult>().Which.Value.As<BulkDeleteResult>().Deleted.Should().HaveCount(2);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(BulkMessageRequest.MaxIds + 1)]
        public async Task BulkDelete_EmptyOrTooManyIds_Returns400(int count)
        {
            await Seed();

            var result = await world.MessagesControllerFor(alice).BulkDelete(new BulkMessageRequest { Ids = Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToArray() });

            result.Result.Should().BeAssignableTo<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
            world.Find(aliceOne).Should().NotBeNull();
        }

        [Fact]
        public async Task BulkDelete_NullBody_Returns400()
        {
            await Seed();

            var result = await world.MessagesControllerFor(alice).BulkDelete(null);

            result.Result.Should().BeAssignableTo<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        }

        [Fact]
        public async Task BulkRelay_ReportsPerMessageResult_IncludingPartialSuccess()
        {
            await Seed();
            var server = Substitute.For<IFakeSmtpServer>();
            server.TryRelayMessage(Arg.Is<Message>(m => m.Id == aliceOne), Arg.Any<MailboxAddress[]>(), RelayMode.Manual)
                .Returns(new RelayResult { RelayRecipients = { new RelayRecipientResult { Email = "x@external.test", RelayDate = DateTime.UtcNow } } });
            server.TryRelayMessage(Arg.Is<Message>(m => m.Id == aliceTwo), Arg.Any<MailboxAddress[]>(), RelayMode.Manual)
                .Returns(new RelayResult { WasBlocked = true, BlockedReason = ExternalDeliveryDisabledException.NotAllowedByRules(new[] { "x@external.test" }) });

            var result = await world.MessagesControllerFor(admin, server: server).BulkRelay(new BulkRelayRequest
            {
                Ids = new[] { aliceOne, aliceTwo, Guid.NewGuid() },
                OverrideRecipientAddresses = new[] { "x@external.test" },
            });

            var items = result.Result.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeOfType<BulkRelayResult>().Which.Results;
            items.Select(i => i.Status).Should().Equal(BulkRelayStatus.Relayed, BulkRelayStatus.Blocked, BulkRelayStatus.NotFound);
            items[1].Detail.Should().StartWith("Relay rules do not allow");
            server.Received(2).TryRelayMessage(Arg.Any<Message>(),
                Arg.Is<MailboxAddress[]>(a => a.Length == 1 && a[0].Address == "x@external.test"), RelayMode.Manual);
        }

        [Fact]
        public async Task BulkRelay_InvalidOverrideAddress_Returns400_AndRelaysNothing()
        {
            await Seed();
            var server = Substitute.For<IFakeSmtpServer>();

            var result = await world.MessagesControllerFor(admin, server: server).BulkRelay(new BulkRelayRequest
            {
                Ids = new[] { aliceOne },
                OverrideRecipientAddresses = new[] { "not an address" },
            });

            result.Result.Should().BeAssignableTo<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
            server.DidNotReceiveWithAnyArgs().TryRelayMessage(default, default, default);
        }

        [Fact]
        public async Task BulkRelay_WithoutOverride_UsesOriginalRecipients()
        {
            await Seed();
            var server = Substitute.For<IFakeSmtpServer>();
            server.TryRelayMessage(Arg.Any<Message>(), Arg.Any<MailboxAddress[]>(), Arg.Any<RelayMode>()).Returns(new RelayResult());

            await world.MessagesControllerFor(admin, server: server).BulkRelay(new BulkRelayRequest { Ids = new[] { aliceOne } });

            server.Received(1).TryRelayMessage(Arg.Any<Message>(), null, RelayMode.Manual);
        }
    }
}
