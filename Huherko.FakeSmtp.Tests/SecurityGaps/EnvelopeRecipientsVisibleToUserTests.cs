using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.SecurityGaps
{
    /// <summary>
    /// NAPRAWIONE w O1 (ADR-037; znalezione w etapie 7, ADR-024; opisane testem w etapie 15, ADR-035). Kolumna To listy
    /// i pola <c>To</c>/<c>Bcc</c> widoku pochodzą z koperty SMTP (wszyscy RCPT TO transakcji). Wcześniej użytkownik
    /// z regułą <c>RECIPIENT_EMAIL</c> widział innych adresatów tej samej transakcji, w tym ukrytych (BCC). Teraz User
    /// bez uprawnienia <c>CanViewAllRecipients</c> widzi z koperty tylko adresy z nagłówków To/Cc i własne.
    /// Pełne scenariusze: <c>Acl/RecipientVisibilityTests</c>.
    /// </summary>
    [Trait(SecurityGapTraits.Category, SecurityGapTraits.FixedCategory)]
    [Trait(SecurityGapTraits.ExpectedToChangeIn, "O1 (po etapie 15)")]
    [Trait(SecurityGapTraits.GapRequirement, "29")]
    public class EnvelopeRecipientsVisibleToUserTests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();

        public void Dispose() => world.Dispose();

        [Fact]
        public async Task User_DoesNotSeeOtherEnvelopeRecipients_IncludingBcc()
        {
            var alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, "alice@example.com"));
            // Jedna transakcja SMTP: nagłówek To = bob, alice i carol w kopercie (BCC).
            Guid id = await world.AddMessage(new TestMessageSpec
            {
                Subject = "bcc",
                Recipients = new[] { "bob@example.com", "alice@example.com", "carol@hidden.example" },
                HeaderTo = new[] { "bob@example.com" },
            });

            var list = await world.MessagesControllerFor(alice).GetSummaries(null, pageSize: 10);
            list.Results.Single().To.Should().NotContain("carol@hidden.example");
            list.Results.Single().To.Should().Contain("alice@example.com");

            var message = await world.MessagesControllerFor(alice).GetMessage(id);
            message.Bcc.Should().Equal("alice@example.com");
        }
    }
}
