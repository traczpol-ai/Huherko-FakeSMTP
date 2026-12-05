using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.SecurityGaps
{
    /// <summary>
    /// NAPRAWIONE w etapie 9 (ADR-026). Wcześniej (etap 2) POP3 <c>PASS</c> przyjmował każde niepuste hasło, także dla
    /// nieznanego loginu, a sesja z <c>AuthenticationRequired=true</c> dostawała mailbox domyślny wskazanego użytkownika
    /// (atakujący bez hasła czytał cudzą pocztę przez RETR). Teraz PASS sprawdza konto z bazy (hasher, blokada), hasła
    /// z <c>ServerOptions.Users</c> nie są brane pod uwagę, a bez logowania RETR/LIST/STAT nic nie zwracają.
    ///
    /// Te same trzy scenariusze co w etapie 2, przeciw prawdziwemu serwerowi POP3 w procesie testu (surowa sesja TCP).
    /// Pozostałe scenariusze: <c>Acl/Pop3AclTests</c> i E2E <c>E2ETests_Pop3Acl</c>.
    /// </summary>
    [Trait(SecurityGapTraits.Category, SecurityGapTraits.FixedCategory)]
    [Trait(SecurityGapTraits.ExpectedToChangeIn, "Etap 9")]
    [Trait(SecurityGapTraits.GapRequirement, "POP3-PASS")]
    public class Pop3PassAcceptsAnyPasswordTests : IDisposable
    {
        private const string AlicePassword = "Pop3-Haslo-Zielone-2026";

        private readonly Pop3AclHarness harness;

        public Pop3PassAcceptsAnyPasswordTests()
        {
            // Konfiguracja z etapu 2: AuthenticationRequired i hasło alice w ServerOptions.Users (mailbox AliceBox).
            harness = new Pop3AclHarness(o =>
            {
                o.AuthenticationRequired = true;
                o.Users = new[] { new UserOptions { Username = "alice", Password = "correct-password", DefaultMailbox = "AliceBox" } };
            });
            var alice = harness.World.CreateUser("alice", Role.AdministratorId);
            harness.World.SetPassword(alice.Id, AlicePassword);
        }

        public void Dispose() => harness.Dispose();

        [Fact]
        public void Pop3Pass_WithWrongPassword_IsRejected()
        {
            using var session = harness.Raw();
            session.Command("USER alice").Should().StartWith("+OK");

            session.Command("PASS definitely-wrong-password").Should().StartWith("-ERR");
            session.Command("STAT").Should().StartWith("-ERR");
        }

        [Fact]
        public void Pop3Pass_ForUnknownUser_IsRejected()
        {
            using var session = harness.Raw();
            session.Command("USER nobody-configured").Should().StartWith("+OK", "USER nie zdradza, czy konto istnieje");

            session.Command("PASS anything").Should().StartWith("-ERR");
        }

        [Fact]
        public void Pop3Pass_WithPasswordFromServerOptionsUsers_IsRejected()
        {
            using var session = harness.Raw();
            session.Login("alice", "correct-password").Should().BeFalse("hasła z konfiguracji nie dotyczą POP3, tylko konto z bazy");
        }

        [Fact]
        public async Task Pop3Retr_AfterWrongPassword_DoesNotReturnVictimsMailboxMessage()
        {
            await harness.World.AddMessage("alice-secret", new[] { "alice@example.com" }, "AliceBox");

            using var session = harness.Raw();
            session.Login("alice", "definitely-wrong-password").Should().BeFalse();

            var (status, lines) = session.MultiLine("RETR 1");
            status.Should().StartWith("-ERR");
            lines.Should().BeEmpty();
            string.Join("\n", lines).Should().NotContain("alice-secret");

            // Kontrola: z poprawnym hasłem konta właściciel czyta swoją wiadomość.
            using var owner = harness.Raw();
            owner.Login("alice", AlicePassword).Should().BeTrue();
            var (ownerStatus, ownerLines) = owner.MultiLine("RETR 1");
            ownerStatus.Should().StartWith("+OK");
            ownerLines.Should().Contain(l => l.Contains("alice-secret"));
        }
    }
}
