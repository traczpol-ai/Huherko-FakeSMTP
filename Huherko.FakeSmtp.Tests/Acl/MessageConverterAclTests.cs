using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Acl;
using Rnwood.SmtpServer;
using Rnwood.SmtpServer.Extensions.Auth;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>Pola ACL wypełniane przy odbiorze wiadomości przez <see cref="MessageConverter"/> (etap 5a).</summary>
    public class MessageConverterAclTests
    {
        private const string Mime =
            "From: \"Newsletter\" <News@Header.Example>\r\n" +
            "To: a@one.example\r\n" +
            "Subject: Test\r\n" +
            "Message-ID: <abc.123@id.example>\r\n" +
            "\r\n" +
            "Body\r\n";

        private static async Task<IMessage> BuildMessage(string from, string[] recipients, string data, ISession session)
        {
            var builder = new MemoryMessageBuilder { From = from, Session = session };
            foreach (string recipient in recipients)
            {
                builder.Recipients.Add(recipient);
            }

            using (Stream stream = await builder.WriteData())
            {
                byte[] bytes = Encoding.UTF8.GetBytes(data);
                await stream.WriteAsync(bytes);
            }

            return await builder.ToMessage();
        }

        private static MemorySession NewSession() => new MemorySession(IPAddress.Parse("::ffff:198.51.100.7"), DateTime.Now)
        {
            ClientName = "client.example",
            LocalEndPoint = new IPEndPoint(IPAddress.Parse("::ffff:10.0.0.5"), 2525),
            Authenticated = true,
            AuthenticationCredentials = new PlainAuthenticationCredentials("smtp-user", "secret-not-stored"),
        };

        private static Task<Message> Convert(IMessage message, string[] deliveredTo, MessageAclDataSource source = MessageAclDataSource.Smtp)
            => new MessageConverter(new MimeProcessingService()).ConvertAsync(message, deliveredTo, source);

        [Fact]
        public async Task SmtpMessage_StoresEnvelopeHeaderAndConnectionFields()
        {
            IMessage smtp = await BuildMessage("Bounce@Envelope.Example",
                new[] { "A@One.Example", "b@xn--bcher-kva.example", "a@one.example" }, Mime, NewSession());

            Message message = await Convert(smtp, new[] { "A@One.Example" });

            message.EnvelopeFrom.Should().Be("bounce@envelope.example");
            message.EnvelopeFromDomain.Should().Be("envelope.example");
            message.HeaderFrom.Should().Be("news@header.example");
            message.HeaderFromDomain.Should().Be("header.example");
            message.MessageIdHeader.Should().Be("abc.123@id.example");
            message.ClientAddress.Should().Be("198.51.100.7");
            message.ClientAddressBytes.Should().Equal(IPAddress.Parse("::ffff:198.51.100.7").GetAddressBytes());
            message.ClientName.Should().Be("client.example");
            message.LocalAddress.Should().Be("10.0.0.5");
            message.LocalPort.Should().Be(2525);
            message.AuthenticatedUser.Should().Be("smtp-user");
            message.AclDataSource.Should().Be(MessageAclDataSource.Smtp);
            message.AclDataGaps.Should().Be(MessageAclDataGaps.None);

            message.Recipients.Select(r => (r.NormalizedAddress, r.Domain, r.IsDelivered, r.Kind)).Should().Equal(
                ("a@one.example", "one.example", true, MessageRecipientKind.EnvelopeRcpt),
                ("b@bücher.example", "bücher.example", false, MessageRecipientKind.EnvelopeRcpt));
            message.Recipients[0].Address.Should().Be("A@One.Example", "adres do wyświetlania zostaje w postaci od klienta");
            message.Recipients[1].Address.Should().Be("b@xn--bcher-kva.example");
        }

        [Fact]
        public async Task IdnRecipientInPunycode_IsMarkedDelivered()
        {
            IMessage smtp = await BuildMessage("s@example.com", new[] { "b@xn--bcher-kva.example" }, Mime, NewSession());

            Message message = await Convert(smtp, new[] { "b@xn--bcher-kva.example" });

            message.Recipients.Should().ContainSingle().Which.IsDelivered.Should().BeTrue();
        }

        [Fact]
        public async Task NullSender_IsKnownEmptyValue_NotAGap()
        {
            IMessage smtp = await BuildMessage("", new[] { "a@one.example" }, Mime, NewSession());

            Message message = await Convert(smtp, new[] { "a@one.example" });

            message.EnvelopeFrom.Should().BeNull();
            message.EnvelopeFromDomain.Should().BeNull();
            message.AclDataGaps.Should().Be(MessageAclDataGaps.None);
        }

        [Fact]
        public async Task UnauthenticatedSession_HasNoUserAndNoGap()
        {
            var session = NewSession();
            session.Authenticated = false;
            session.AuthenticationCredentials = null;
            IMessage smtp = await BuildMessage("s@example.com", new[] { "a@one.example" }, Mime, session);

            Message message = await Convert(smtp, new[] { "a@one.example" });

            message.AuthenticatedUser.Should().BeNull();
            message.AclDataGaps.Should().Be(MessageAclDataGaps.None);
        }

        [Fact]
        public async Task SessionWithoutLocalEndpoint_MarksListenerGapOnly()
        {
            var session = NewSession();
            session.LocalEndPoint = null;
            IMessage smtp = await BuildMessage("s@example.com", new[] { "a@one.example" }, Mime, session);

            Message message = await Convert(smtp, new[] { "a@one.example" });

            message.LocalPort.Should().BeNull();
            message.AclDataGaps.Should().Be(MessageAclDataGaps.LocalEndpoint);
        }

        [Fact]
        public async Task ImportedMessage_WithoutSession_MarksEnvelopeAndConnectionGaps()
        {
            IMessage imported = await BuildMessage("news@header.example", new[] { "a@one.example" }, Mime, session: null);

            Message message = await Convert(imported, new[] { "a@one.example" }, MessageAclDataSource.Imported);

            message.AclDataSource.Should().Be(MessageAclDataSource.Imported);
            message.EnvelopeFrom.Should().Be("news@header.example", "koperta odtworzona z nagłówków jest zapisana, ale oznaczona");
            message.Recipients.Should().ContainSingle();
            message.ClientAddress.Should().BeNull();
            message.AclDataGaps.Should().Be(
                MessageAclDataGaps.EnvelopeSender | MessageAclDataGaps.EnvelopeRecipients |
                MessageAclDataGaps.ClientAddress | MessageAclDataGaps.ClientName |
                MessageAclDataGaps.LocalEndpoint | MessageAclDataGaps.AuthenticatedUser);
        }

        [Fact]
        public async Task MalformedMime_MarksHeaderFromGap()
        {
            IMessage smtp = await BuildMessage("s@example.com", new[] { "a@one.example" }, "no headers here", NewSession());

            Message message = await Convert(smtp, new[] { "a@one.example" });

            message.HeaderFrom.Should().BeNull();
            message.MessageIdHeader.Should().BeNull();
            message.AclDataGaps.Should().Be(MessageAclDataGaps.HeaderFrom);
        }

        [Fact]
        public async Task MissingFromHeader_IsKnownEmptyValue_NotAGap()
        {
            IMessage smtp = await BuildMessage("s@example.com", new[] { "a@one.example" }, "Subject: x\r\n\r\nbody\r\n", NewSession());

            Message message = await Convert(smtp, new[] { "a@one.example" });

            message.HeaderFrom.Should().BeNull();
            message.AclDataGaps.Should().Be(MessageAclDataGaps.None);
        }

        [Fact]
        public async Task GroupSyntaxInFromHeader_UsesFirstMailbox()
        {
            string mime = "From: Team: First@Group.Example, second@group.example;\r\n\r\nbody\r\n";
            IMessage smtp = await BuildMessage("s@example.com", new[] { "a@one.example" }, mime, NewSession());

            Message message = await Convert(smtp, new[] { "a@one.example" });

            message.HeaderFrom.Should().Be("first@group.example");
        }

        [Fact]
        public async Task CopiesPerMailbox_HaveIndependentRecipientRowsAndDeliveryFlags()
        {
            IMessage smtp = await BuildMessage("s@example.com", new[] { "a@one.example", "b@two.example" }, Mime, NewSession());

            Message forMailboxA = await Convert(smtp, new[] { "a@one.example" });
            Message forMailboxB = await Convert(smtp, new[] { "b@two.example" });

            forMailboxA.Recipients.Select(r => (r.NormalizedAddress, r.IsDelivered)).Should().Equal(
                ("a@one.example", true), ("b@two.example", false));
            forMailboxB.Recipients.Select(r => (r.NormalizedAddress, r.IsDelivered)).Should().Equal(
                ("a@one.example", false), ("b@two.example", true));
            forMailboxA.Recipients.Should().NotIntersectWith(forMailboxB.Recipients);
        }

        [Fact]
        public void CopyTo_ClonesFieldsAndRecipientsWithoutSharingEntities()
        {
            var source = new Message { Id = Guid.NewGuid() };
            MessageAclDataBuilder.Populate(source, new MessageAclInput
            {
                Source = MessageAclDataSource.Smtp,
                Data = Encoding.UTF8.GetBytes(Mime),
                EnvelopeKnown = true,
                EnvelopeFrom = "s@example.com",
                EnvelopeRecipients = new[] { "a@one.example" },
                DeliveredTo = new[] { "a@one.example" },
                ConnectionKnown = true,
                ClientAddress = IPAddress.Parse("192.0.2.1"),
                LocalEndpointKnown = true,
                LocalEndPoint = new IPEndPoint(IPAddress.Any, 25),
                AuthenticationKnown = true,
            });
            var target = new Message { Id = Guid.NewGuid() };

            MessageAclDataBuilder.CopyTo(source, target);

            target.Should().BeEquivalentTo(source, o => o
                .Including(m => m.EnvelopeFrom).Including(m => m.HeaderFrom).Including(m => m.ClientAddress)
                .Including(m => m.ClientAddressBytes).Including(m => m.LocalPort).Including(m => m.AclDataSource)
                .Including(m => m.AclDataGaps));
            target.Recipients.Should().ContainSingle().Which.Should().NotBeSameAs(source.Recipients[0]);
            target.Recipients[0].NormalizedAddress.Should().Be("a@one.example");
            target.ClientAddressBytes.Should().NotBeSameAs(source.ClientAddressBytes);
        }
    }
}
