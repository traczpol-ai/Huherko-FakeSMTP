using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Service;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Stage11
{
    /// <summary>Audit stage 11 (S11-009, S11-013, S11-014, S11-015).</summary>
    public class ServerRobustnessTests
    {
        [Fact]
        public async Task CodeAfterAQueuedAction_DoesNotRunOnTheQueueThread()
        {
            var queue = new TaskQueue(NullLogger<TaskQueue>.Instance);
            queue.Start();
            using var release = new ManualResetEventSlim();
            using var started = new ManualResetEventSlim();

            async Task Blocked()
            {
                await queue.QueueTask(started.Wait, false).ConfigureAwait(false);
                release.Wait(TimeSpan.FromSeconds(20));
            }

            Task blocked = Blocked();
            started.Set();
            Task second = queue.QueueTask(() => { }, false);
            try
            {
                await second.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                release.Set();
                await blocked;
            }
        }

        [Fact]
        public async Task ActiveSession_IsNotDeleted_FinishedSessionIs()
        {
            Guid active = Guid.NewGuid();
            Guid finished = Guid.NewGuid();
            var server = Substitute.For<IFakeSmtpServer>();
            server.IsSessionActive(active).Returns(true);
            var controller = new SessionsController(null, server);

            (await controller.Delete(active)).Should().BeOfType<ConflictObjectResult>();
            await server.DidNotReceive().DeleteSession(active);
            (await controller.Delete(finished)).Should().BeOfType<OkResult>();
            await server.Received(1).DeleteSession(finished);
        }

        private static MessagesController CreateMessagesController(IFakeSmtpServer server, Guid messageId)
        {
            var repository = Substitute.For<IMessagesRepository>();
            repository.TryGetMessageInScope(Arg.Any<Guid>(), Arg.Any<AccessPrincipal>(), Arg.Any<bool>())
                .Returns(Task.FromResult(new Message { Id = messageId }));
            return new MessagesController(repository, server, new MimeProcessingService(), TestAccess.Administrator)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
            };
        }

        [Theory]
        [InlineData("not an address <")]
        [InlineData("")]
        [InlineData(null)]
        public async Task Relay_ToAnInvalidAddress_IsABadRequest(string address)
        {
            var server = Substitute.For<IFakeSmtpServer>();
            Guid id = Guid.NewGuid();

            var result = await CreateMessagesController(server, id).RelayMessage(id, new ApiModel.MessageRelayOptions { OverrideRecipientAddresses = new[] { address } });

            result.Should().BeOfType<BadRequestObjectResult>();
            server.DidNotReceiveWithAnyArgs().TryRelayMessage(default, default, default);
        }

        [Fact]
        public async Task Compose_WithATooLargeAttachment_IsABadRequest()
        {
            var server = Substitute.For<IFakeSmtpServer>();
            var file = Substitute.For<IFormFile>();
            file.Length.Returns(200L * 1024 * 1024);
            file.FileName.Returns("big.bin");

            var result = await CreateMessagesController(server, Guid.NewGuid()).Send("to@example.com", null, null, "from@example.com", false, "s", "<p>x</p>", new List<IFormFile> { file });

            result.Should().BeOfType<BadRequestObjectResult>();
        }

        [Fact]
        public void MimeBackfill_FillsOldMessages_Once_AndLeavesMessagesWithoutTextAlone()
        {
            using var world = new AclWorld();
            Message Create(string metadata, string text) => new()
            {
                Id = Guid.NewGuid(), From = "a@example.com", To = "b@example.com", DeliveredTo = "b@example.com", Subject = "s", ReceivedDate = DateTime.UtcNow,
                Data = Encoding.ASCII.GetBytes("From: a@example.com\r\nSubject: s\r\nContent-Type: application/pdf\r\nContent-Transfer-Encoding: base64\r\n\r\nAAAA\r\n"),
                MimeMetadata = metadata, BodyText = text,
            };
            var old = Enumerable.Range(0, MimeMetadataBackfill.BatchSize + 1).Select(_ => Create(null, null)).ToList();
            Message attachmentOnly = Create("{\"marker\":1}", "");
            using (var db = world.NewContext())
            {
                db.Messages.AddRange(old);
                db.Messages.Add(attachmentOnly);
                db.SaveChanges();
            }

            MimeMetadataBackfill.Run(world.NewContext()).Should().Be(old.Count);
            MimeMetadataBackfill.Run(world.NewContext()).Should().Be(0, "an empty text is a valid result");

            using var check = world.NewContext();
            check.Messages.Count(m => m.MimeMetadata == null || m.BodyText == null).Should().Be(0);
            check.Messages.Single(m => m.Id == attachmentOnly.Id).MimeMetadata.Should().Be("{\"marker\":1}");
        }
    }
}
