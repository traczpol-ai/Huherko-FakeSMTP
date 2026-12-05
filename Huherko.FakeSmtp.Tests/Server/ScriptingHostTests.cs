using System;
using System.Text;
using AwesomeAssertions;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Rnwood.SmtpServer;
using Rnwood.SmtpServer.Extensions.Auth;
using Xunit;
using ServerOptions = Huherko.FakeSmtp.Server.Settings.ServerOptions;

namespace Huherko.FakeSmtp.Tests.Server
{
    /// <summary>
    /// Testy regresji skryptów JavaScript (Jint): przykłady z komentarzy appsettings.json muszą działać
    /// po aktualizacji silnika (Jint 3 -> 4, parser Esprima -> Acornima).
    /// </summary>
    public class ScriptingHostTests
    {
        private static ScriptingHost Host(string autoRelay = null, string credentials = null, string recipient = null,
            string message = null, string command = null)
        {
            var relay = new RelayOptions { AutomaticRelayExpression = autoRelay };
            var server = new ServerOptions
            {
                CredentialsValidationExpression = credentials,
                RecipientValidationExpression = recipient,
                MessageValidationExpression = message,
                CommandValidationExpression = command,
            };
            return new ScriptingHost(new TestOptionsMonitor<RelayOptions>(relay), new TestOptionsMonitor<ServerOptions>(server));
        }

        private static ApiModel.Message Message(string subject = "Test QP 19")
        {
            string mime = $"From: a@example.com\r\nTo: b@example.com\r\nSubject: {subject}\r\n\r\nbody\r\n";
            return new ApiModel.Message(new DbModel.Message
            {
                Id = Guid.NewGuid(),
                From = "a@example.com",
                To = "b@example.com",
                Subject = subject,
                ReceivedDate = DateTime.UtcNow,
                Data = Encoding.ASCII.GetBytes(mime),
                Session = new DbModel.Session { StartDate = DateTime.UtcNow },
            });
        }

        private static ApiModel.Session Session() => new(new DbModel.Session { Id = Guid.NewGuid(), StartDate = DateTime.UtcNow, ClientAddress = "127.0.0.1", ClientName = "rob" });

        [Fact]
        public void AutoRelay_NoExpression_RelaysNothing()
        {
            Host().GetAutoRelayRecipients(Message(), "x@example.com", Session()).Should().BeEmpty();
        }

        [Fact]
        public void AutoRelay_TrueResult_RelaysToOriginalRecipient()
        {
            Host("message.subject.includes('QP')").GetAutoRelayRecipients(Message(), "x@example.com", Session())
                .Should().Equal("x@example.com");
        }

        [Fact]
        public void AutoRelay_FalseResult_RelaysNothing()
        {
            Host("message.subject.includes('nope')").GetAutoRelayRecipients(Message(), "x@example.com", Session())
                .Should().BeEmpty();
        }

        [Fact]
        public void AutoRelay_StringResult_UsesRegexReplacement()
        {
            Host("recipient.replace(/@mailinator.com$/,'@example.com')")
                .GetAutoRelayRecipients(Message(), "joe@mailinator.com", Session()).Should().Equal("joe@example.com");
        }

        [Fact]
        public void AutoRelay_TernaryWithNull_RelaysNothingOrNewRecipient()
        {
            var host = Host("message.subject.includes('QP') ? 'newrecip@test.com' : null");
            host.GetAutoRelayRecipients(Message("QP"), "x@example.com", Session()).Should().Equal("newrecip@test.com");
            host.GetAutoRelayRecipients(Message("other"), "x@example.com", Session()).Should().BeEmpty();
        }

        [Fact]
        public void AutoRelay_ArrayResult_RelaysToAll()
        {
            Host("['a@x.test', 'b@x.test']").GetAutoRelayRecipients(Message(), "x@example.com", Session())
                .Should().Equal("a@x.test", "b@x.test");
        }

        [Fact]
        public void AutoRelay_SyntaxError_IsIgnored()
        {
            Host("message.subject.includes(").GetAutoRelayRecipients(Message(), "x@example.com", Session()).Should().BeEmpty();
        }

        [Fact]
        public void AutoRelay_RuntimeError_RelaysNothing()
        {
            Host("undefinedFunction()").GetAutoRelayRecipients(Message(), "x@example.com", Session()).Should().BeEmpty();
        }

        [Fact]
        public void AutoRelay_UsesSessionProperties()
        {
            Host("session.clientName == 'rob'").GetAutoRelayRecipients(Message(), "x@example.com", Session())
                .Should().Equal("x@example.com");
        }

        [Fact]
        public void Credentials_DocumentedExample_AcceptsAndRejects()
        {
            var host = Host(credentials: "credentials.Type == 'USERNAME_PASSWORD' && credentials.username == 'rob' && credentials.password == 'pass'");
            host.ValidateCredentials(Session(), new PlainAuthenticationCredentials("rob", "pass"), null)
                .Should().Be(AuthenticationResult.Success);
            host.ValidateCredentials(Session(), new PlainAuthenticationCredentials("rob", "bad"), null)
                .Should().Be(AuthenticationResult.Failure);
        }

        [Fact]
        public void Credentials_NoExpression_ReturnsNull()
        {
            Host().ValidateCredentials(Session(), new PlainAuthenticationCredentials("rob", "pass"), null).Should().BeNull();
        }

        [Fact]
        public void Credentials_RuntimeError_IsTemporaryFailure()
        {
            Host(credentials: "throw new Error('x')").ValidateCredentials(Session(), new PlainAuthenticationCredentials("rob", "pass"), null)
                .Should().Be(AuthenticationResult.TemporaryFailure);
        }

        [Fact]
        public void Recipient_DocumentedExamples()
        {
            Host(recipient: "recipient == \"foo@bar.com\"").ValidateRecipient(Session(), "foo@bar.com", null).Should().BeTrue();
            Host(recipient: "recipient == \"foo@bar.com\"").ValidateRecipient(Session(), "other@bar.com", null).Should().BeFalse();
            Host(recipient: "recipient != \"foo@bar.com\"").ValidateRecipient(Session(), "foo@bar.com", null).Should().BeFalse();
            Host().ValidateRecipient(Session(), "any@bar.com", null).Should().BeTrue();
        }

        [Fact]
        public void Message_BooleanNumberAndStringResults()
        {
            Host(message: "!message.subject.includes(\"19\")").ValidateMessage(Message("ok"), Session(), null).Should().BeNull();
            Host(message: "!message.subject.includes(\"19\")").ValidateMessage(Message("ver 19"), Session(), null)!.Code
                .Should().Be((int)StandardSmtpResponseCode.TransactionFailed);
            Host(message: "message.subject.includes(\"19\") ? 441 : null").ValidateMessage(Message("ver 19"), Session(), null)!.Code
                .Should().Be(441);
            var custom = Host(message: "'Odrzucone przez skrypt'").ValidateMessage(Message(), Session(), null);
            custom!.Message.Should().Be("Odrzucone przez skrypt");
        }

        [Fact]
        public void Command_DocumentedExamples_IncludingErrorFunction()
        {
            // true = polecenie przyjęte, false = odrzucone kodem 554.
            var reject = Host(command: "!(command.Verb == \"HELO\" && command.ArgumentsText == \"rob\")");
            reject.ValidateCommand(new SmtpCommand("HELO rob"), Session(), null)!.Code.Should().Be((int)StandardSmtpResponseCode.TransactionFailed);
            reject.ValidateCommand(new SmtpCommand("HELO other"), Session(), null).Should().BeNull();

            var custom = Host(command: "command.Verb == \"HELO\" && command.ArgumentsText == \"rob\" ? error(123, \"Rob is not welcome here\") : null");
            var response = custom.ValidateCommand(new SmtpCommand("HELO rob"), Session(), null);
            response!.Code.Should().Be(123);
            response.Message.Should().Be("Rob is not welcome here");
            custom.ValidateCommand(new SmtpCommand("HELO other"), Session(), null).Should().BeNull();
        }

        [Fact]
        public void StandardApi_RandomReturnsNumberInRange()
        {
            Host(recipient: "random(1, 3) >= 1").ValidateRecipient(Session(), "a@b.c", null).Should().BeTrue();
        }
    }
}
