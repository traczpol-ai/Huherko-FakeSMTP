using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc;
using MimeKit;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Transfer;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>ADR-089: właściciel zaimportowanej wiadomości dodaje i cofa dostęp po imporcie; Bcc nie trafia do treści.</summary>
    public class MessageShareTests : IDisposable
    {
        private readonly AclWorld world = new();
        private AppUser alice;
        private AppUser bob;
        private AppUser carol;
        private AppUser admin;

        public void Dispose() => world.Dispose();

        private void Seed()
        {
            alice = world.CreateUser("alice");
            bob = world.CreateUser("bob");
            carol = world.CreateUser("carol");
            admin = world.CreateUser("admin", Role.AdministratorId);
            world.EnsureMailbox("Default");
        }

        private static byte[] Eml(string subject, string bcc = null)
        {
            var mime = new MimeMessage();
            mime.From.Add(new MailboxAddress("Jan", "jan@firma.example"));
            mime.To.Add(new MailboxAddress("Team", "team@example.com"));
            if (bcc != null)
            {
                mime.Bcc.Add(new MailboxAddress("Ukryty", bcc));
            }

            mime.Subject = subject;
            mime.Body = new TextPart("plain") { Text = "Hello" };
            using var stream = new MemoryStream();
            mime.WriteTo(stream);
            return stream.ToArray();
        }

        private async Task<Guid> ImportAs(AppUser user, byte[] data)
        {
            var principal = await new MessageAccessService(world.NewContext()).GetPrincipalAsync(user.Id);
            var result = await world.ImportService().ImportAsync(principal, "m.eml", data, new ImportOptions());
            result.Success.Should().BeTrue(result.Error);
            return result.MessageId.Value;
        }

        private async Task<bool> CanSee(AppUser user, Guid id)
        {
            try
            {
                await world.MessagesControllerFor(user).DownloadMessage(id);
                return true;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
        }

        private static MessageShareList Body(IActionResult result) => result.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<MessageShareList>().Subject;

        [Fact]
        public async Task Owner_SharesAfterImport_AndRevokes()
        {
            Seed();
            Guid id = await ImportAs(alice, Eml("Do podziału"));
            (await CanSee(bob, id)).Should().BeFalse();

            var added = Body(await world.SharesControllerFor(alice).Add(id, new MessageSharesController.ShareRequest { UserIds = new[] { bob.Id } }));
            added.Shares.Select(s => s.UserName).Should().BeEquivalentTo("alice", "bob");
            (await CanSee(bob, id)).Should().BeTrue();
            (await CanSee(carol, id)).Should().BeFalse();

            long bobGrant = added.Shares.Single(s => s.UserName == "bob").GrantId;
            Body(await world.SharesControllerFor(alice).Revoke(id, bobGrant)).Shares.Should().ContainSingle();
            (await CanSee(bob, id)).Should().BeFalse("cofnięcie działa od razu");

            // Ponowne nadanie jest idempotentne.
            await world.SharesControllerFor(alice).Add(id, new MessageSharesController.ShareRequest { UserIds = new[] { bob.Id } });
            Body(await world.SharesControllerFor(alice).Add(id, new MessageSharesController.ShareRequest { UserIds = new[] { bob.Id } })).Shares.Should().HaveCount(2);
        }

        [Fact]
        public async Task Owner_SharesWithGroup_AndMembersSee()
        {
            Seed();
            long team = await world.CreateUserGroup("team", true, carol.Id);
            Guid id = await ImportAs(alice, Eml("Dla grupy"));
            await world.SharesControllerFor(alice).Add(id, new MessageSharesController.ShareRequest { GroupIds = new[] { team } });
            (await CanSee(carol, id)).Should().BeTrue();
        }

        [Fact]
        public async Task Grantee_AndOutsider_CannotManageShares()
        {
            Seed();
            Guid id = await ImportAs(alice, Eml("Moje"));
            await world.SharesControllerFor(alice).Add(id, new MessageSharesController.ShareRequest { UserIds = new[] { bob.Id } });

            foreach (var user in new[] { bob, carol })
            {
                var controller = world.SharesControllerFor(user);
                (await controller.List(id)).Should().BeOfType<NotFoundObjectResult>("odbiorca ani obcy nie zarządza dostępem");
                (await controller.Add(id, new MessageSharesController.ShareRequest { UserIds = new[] { carol.Id } })).Should().BeOfType<NotFoundObjectResult>();
                (await controller.Revoke(id, 1)).Should().BeOfType<NotFoundObjectResult>();
            }

            (await CanSee(carol, id)).Should().BeFalse("odbiorca nie może udostępniać dalej");
        }

        [Fact]
        public async Task OwnersOwnAccess_CannotBeRevoked_AndInvalidTargetsAreRejected()
        {
            Seed();
            Guid id = await ImportAs(alice, Eml("Własny"));
            var controller = world.SharesControllerFor(alice);
            long own = Body(await controller.List(id)).Shares.Single().GrantId;

            (await controller.Revoke(id, own)).Should().BeOfType<BadRequestObjectResult>();
            (await controller.Add(id, new MessageSharesController.ShareRequest { UserIds = new[] { Guid.NewGuid() } })).Should().BeOfType<BadRequestObjectResult>();
            (await controller.Add(id, new MessageSharesController.ShareRequest())).Should().BeOfType<BadRequestObjectResult>();
            (await CanSee(alice, id)).Should().BeTrue();
        }

        [Fact]
        public async Task Administrator_CanManageShares_ButSharingDoesNotApplyToSmtpMessages()
        {
            Seed();
            Guid id = await ImportAs(alice, Eml("Admin"));
            var adminController = world.SharesControllerFor(admin);
            Body(await adminController.Add(id, new MessageSharesController.ShareRequest { UserIds = new[] { carol.Id } })).Shares.Should().HaveCount(2);
            (await CanSee(carol, id)).Should().BeTrue();

            Guid smtp = await world.AddMessage(new TestMessageSpec { Subject = "z sieci", Recipients = new[] { "alice@example.com" } });
            (await world.SharesControllerFor(alice).Add(smtp, new MessageSharesController.ShareRequest { UserIds = new[] { bob.Id } })).Should().BeOfType<NotFoundObjectResult>("poczta z SMTP trzyma się reguł ACL");
        }

        [Fact]
        public async Task Import_DoesNotStoreBccHeader_SoSharedCopiesCannotLeakIt()
        {
            Seed();
            Guid id = await ImportAs(alice, Eml("Z ukrytym", bcc: "ukryty@example.com"));
            await world.SharesControllerFor(alice).Add(id, new MessageSharesController.ShareRequest { UserIds = new[] { bob.Id } });

            string raw = System.Text.Encoding.UTF8.GetString(world.Find(id).Data);
            raw.Should().NotContain("ukryty@example.com").And.NotContain("Bcc:");
            var summary = (await world.MessagesControllerFor(bob).GetMessage(id));
            summary.Bcc.Should().BeEmpty("odbiorca udostępnienia nie widzi ukrytych odbiorców z koperty");
        }

        [Fact]
        public async Task ShareAndRevoke_AreAudited_WithoutContent()
        {
            Seed();
            Guid id = await ImportAs(alice, Eml("Audyt", bcc: null));
            var added = Body(await world.SharesControllerFor(alice).Add(id, new MessageSharesController.ShareRequest { UserIds = new[] { bob.Id } }));
            await world.SharesControllerFor(alice).Revoke(id, added.Shares.Single(s => s.UserName == "bob").GrantId);

            var actions = world.AuditEvents().Select(e => e.Action).ToList();
            actions.Should().Contain(AuditActions.MessageShared).And.Contain(AuditActions.MessageShareRevoked);
            world.AuditEvents().Where(e => e.Action.StartsWith("message.share")).Select(e => e.DetailsJson).Should().NotContain(d => d.Contains("Hello"));
        }
    }
}
