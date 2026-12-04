using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Rnwood.Smtp4dev.DbModel;
using Rnwood.Smtp4dev.Tests.TestHelpers;
using Xunit;

namespace Rnwood.Smtp4dev.Tests.SecurityGaps
{
    /// <summary>
    /// OTWARTE (znalezione w etapie 7, ADR-024; opisane testem w etapie 15, ADR-035). Kolumna To listy
    /// (<c>MessageSummary.To</c>) i pola <c>To</c>/<c>Bcc</c> widoku wiadomości pochodzą z koperty SMTP (wszyscy RCPT TO
    /// transakcji), więc użytkownik z regułą <c>RECIPIENT_EMAIL</c> widzi także innych adresatów tej samej transakcji,
    /// w tym ukrytych (BCC), których nagłówki nie pokazują. Treść i nagłówki wiadomości są poprawne; problemem jest
    /// tylko prezentacja koperty zwykłemu użytkownikowi. Test przechodzi dziś celowo.
    /// </summary>
    [Trait(SecurityGapTraits.Category, SecurityGapTraits.CharacterizationCategory)]
    [Trait(SecurityGapTraits.ExpectedToChangeIn, "Otwarte (propozycja w raporcie etapu 15)")]
    [Trait(SecurityGapTraits.GapRequirement, "29")]
    public class EnvelopeRecipientsVisibleToUserTests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();

        public void Dispose() => world.Dispose();

        [Fact]
        public async Task SecurityGap_UserSeesOtherEnvelopeRecipients_IncludingBcc()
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
            // DOCELOWO: list.Results.Single().To nie zawiera "carol@hidden.example" (dla User tylko nagłówek To albo jego adres).
            list.Results.Single().To.Should().Contain("carol@hidden.example");

            var message = await world.MessagesControllerFor(alice).GetMessage(id);
            // DOCELOWO: message.Bcc dla User = tylko adresy z jego zakresu (alice) albo puste.
            message.Bcc.Should().Contain("carol@hidden.example");
        }
    }
}
