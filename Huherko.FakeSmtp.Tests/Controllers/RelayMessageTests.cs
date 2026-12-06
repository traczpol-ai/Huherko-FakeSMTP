using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using NSubstitute;
using Huherko.FakeSmtp.ApiModel;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Xunit;
using Message = Huherko.FakeSmtp.DbModel.Message;

namespace Huherko.FakeSmtp.Tests.Controllers
{
    public class RelayMessagesTests : IDisposable
    {
        private readonly MessagesController controller;
        private readonly IMessagesRepository messagesRepository;
        private readonly IFakeSmtpServer server;
        private readonly FakeSmtpDbContext context;

        public RelayMessagesTests()
        {
            messagesRepository = Substitute.For<IMessagesRepository>();
            server = Substitute.For<IFakeSmtpServer>();
            controller = new MessagesController(messagesRepository, server, new MimeProcessingService(), Huherko.FakeSmtp.Tests.TestHelpers.TestAccess.Administrator);
            var sqlLiteForTesting = new SqliteInMemory();
            context = new FakeSmtpDbContext(sqlLiteForTesting.ContextOptions);
            InitRepo();
            messagesRepository.GetMessages(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>())
                .Returns(context.Messages);
                            messagesRepository.TryGetMessageInScope(Arg.Any<Guid>(), Arg.Any<Huherko.FakeSmtp.Server.Acl.AccessPrincipal>(), Arg.Any<bool>())
  
                .ReturnsForAnyArgs((call) => context.Messages.SingleOrDefaultAsync(m => m.Id == call.Arg<Guid>()));
            messagesRepository.DbContext.Returns(context);
        }

        [Fact]
        public async Task CanRelayMessageAndPersistResult()
        {
            // setup
            var messageId = GetData().First().Id;

            server.TryRelayMessage(Arg.Any<DbModel.Message>(), Arg.Any<MailboxAddress[]>(), Arg.Any<Huherko.FakeSmtp.Server.Relay.RelayMode>()).Returns(new RelayResult()
            {
                RelayRecipients = new List<RelayRecipientResult>()
                    { new RelayRecipientResult { Email = "relay@blah.com", RelayDate = DateTime.UtcNow } }
            });

            // act
            var result = await controller.RelayMessage(messageId,
                new MessageRelayOptions() { OverrideRecipientAddresses = new[] { "test@foo.bar" } });

            // expect ok result
            result.Should().BeOfType<OkResult>();

            var relay = context.MessageRelays.FirstOrDefault(mr => mr.MessageId == messageId);
            //expect MessageRelay persisted. 
            relay.Should().NotBeNull();
        }

        private IEnumerable<Message> GetData()
        {
            return new List<Message>() { new Message() { Id = new Guid("7476cf62-03e4-4d58-93ac-1cd143ba8653") } };
        }

        private void InitRepo()
        {
            context.Messages.AddRange(GetData());
            context.SaveChanges();
        }

        public void Dispose()
        {
            context?.Dispose();
        }
    }
}