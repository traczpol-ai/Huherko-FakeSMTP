using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>ADR-054: wyrażenie tekstowe zapisane jako reguły daje ten sam zakres co test na danych przykładowych.</summary>
    public class AccessExpressionIntegrationTests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();

        public void Dispose() => world.Dispose();

        private static readonly (string Subject, AccessSampleMessage Sample)[] Data =
        {
            ("m1", new AccessSampleMessage { EnvelopeFrom = "a@one.example", HeaderFrom = "a@one.example", Recipients = { "bob@x.test" }, ClientAddress = "10.1.2.3", LocalPort = 2525 }),
            ("m2", new AccessSampleMessage { EnvelopeFrom = "b@two.example", HeaderFrom = "b@two.example", Recipients = { "carol@x.test" }, ClientAddress = "192.168.5.9", LocalPort = 2525 }),
            ("m3", new AccessSampleMessage { EnvelopeFrom = "c@one.example", HeaderFrom = "c@one.example", Recipients = { "bob@x.test", "carol@x.test" }, ClientAddress = "172.16.0.1", LocalPort = 587 }),
            ("m4", new AccessSampleMessage { EnvelopeFrom = "d@three.example", HeaderFrom = "d@three.example", Recipients = { "dave@x.test" }, ClientAddress = "2001:db8::1", LocalPort = 25 }),
        };

        [Theory]
        [InlineData("RECIPIENT_EMAIL = bob@x.test")]
        [InlineData("SENDER_DOMAIN = one.example AND SMTP_LISTENER = 2525")]
        [InlineData("SOURCE_IP_SUBNET = 10.0.0.0/8 OR SOURCE_IP_SUBNET = 192.168.0.0/16")]
        [InlineData("(RECIPIENT_EMAIL = bob@x.test OR RECIPIENT_EMAIL = dave@x.test) AND SOURCE_IP_SUBNET = 172.16.0.0/12")]
        [InlineData("SOURCE_IP = 2001:db8::1 OR HEADER_FROM = b@two.example")]
        [InlineData("SMTP_LISTENER = 587 AND SENDER_DOMAIN = nothing.example")]
        public async Task ExpressionScope_MatchesSampleTest(string expression)
        {
            foreach (var (subject, sample) in Data)
            {
                await world.AddMessage(new TestMessageSpec
                {
                    Subject = subject,
                    Recipients = sample.Recipients.ToArray(),
                    EnvelopeFrom = sample.EnvelopeFrom,
                    HeaderFrom = sample.HeaderFrom,
                    ClientIp = sample.ClientAddress,
                    LocalPort = sample.LocalPort,
                });
            }

            var parsed = AccessExpression.Parse(expression);
            parsed.Succeeded.Should().BeTrue();

            var alice = world.CreateUser("alice");
            var result = await new AccessRuleAdministrationService(world.NewContext(), new MessageAccessService(world.NewContext()))
                .ReplaceAsync(Guid.Empty, alice.Id, AccessExpressionConverter.ToInput(parsed.Root));
            result.Succeeded.Should().BeTrue(string.Join(";", result.Errors.SelectMany(e => e.Value)));

            var page = await world.MessagesControllerFor(alice).GetSummaries(null, pageSize: 50);
            string[] fromDatabase = page.Results.Select(r => r.Subject).OrderBy(s => s).ToArray();

            var predicate = new MessageAccessService(world.NewContext()).GetScopePredicate(AccessPrincipal.User(Guid.NewGuid(), new[] { parsed.Root }));
            string[] fromSamples = Data.Where(d => AccessExpressionTester.Matches(predicate, AccessExpressionTester.BuildMessage(d.Sample)))
                .Select(d => d.Subject).OrderBy(s => s).ToArray();

            fromDatabase.Should().Equal(fromSamples);

            // Zapisane reguły odczytane z powrotem dają to samo wyrażenie (kształt kanoniczny).
            var view = await new AccessRuleAdministrationService(world.NewContext(), new MessageAccessService(world.NewContext())).GetAsync(alice.Id);
            AccessExpression.Format(AccessExpressionConverter.FromView(view)).Should().Be(AccessExpression.Format(parsed.Root));
        }

        [Fact]
        public void Sample_WithInvalidIp_IsRejected()
        {
            Action act = () => AccessExpressionTester.BuildMessage(new AccessSampleMessage { ClientAddress = "not-an-ip" });
            act.Should().Throw<ArgumentException>();
        }

        [Fact]
        public void Sample_WithoutClientAddress_DoesNotMatchIpRules()
        {
            var parsed = AccessExpression.Parse("SOURCE_IP_SUBNET = 0.0.0.0/0");
            var predicate = new MessageAccessService(world.NewContext()).GetScopePredicate(AccessPrincipal.User(Guid.NewGuid(), new[] { parsed.Root }));
            AccessExpressionTester.Matches(predicate, AccessExpressionTester.BuildMessage(new AccessSampleMessage { HeaderFrom = "a@x.test" })).Should().BeFalse();
        }
    }
}
