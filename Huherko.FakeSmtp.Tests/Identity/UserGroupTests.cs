using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    /// <summary>ADR-053: grupy użytkowników i uprawnienia efektywne.</summary>
    public class UserGroupTests : IDisposable
    {
        private readonly SqliteInMemory db = new SqliteInMemory();

        public void Dispose() => db.Dispose();

        private FakeSmtpDbContext NewContext() => new FakeSmtpDbContext(db.ContextOptions);

        private async Task<AppUser> AddUser(string name, bool mark = false, bool delete = false, bool viewAll = false)
        {
            await using var context = NewContext();
            var user = new AppUser
            {
                UserName = name,
                NormalizedUserName = AppUser.NormalizeUserName(name),
                RoleId = Role.UserId,
                IsEnabled = true,
                CanMarkMessagesRead = mark,
                CanDeleteMessages = delete,
                CanViewAllRecipients = viewAll,
            };
            context.AppUsers.Add(user);
            await context.SaveChangesAsync();
            return user;
        }

        private async Task<T> With<T>(Func<UserGroupAdministrationService, Task<T>> action)
        {
            await using var context = NewContext();
            return await action(new UserGroupAdministrationService(context));
        }

        private async Task<GroupGrants> Grants(Guid userId)
        {
            await using var context = NewContext();
            return await UserGroupPermissions.LoadAsync(context, userId);
        }

        [Fact]
        public async Task Create_ValidatesNameAndRejectsDuplicates()
        {
            (await With(s => s.CreateAsync(Guid.Empty, new UserGroupCommand { Name = "  " }))).Outcome.Should().Be(UserGroupOutcome.Invalid);
            (await With(s => s.CreateAsync(Guid.Empty, new UserGroupCommand { Name = new string('x', 101) }))).Outcome.Should().Be(UserGroupOutcome.Invalid);
            (await With(s => s.CreateAsync(Guid.Empty, new UserGroupCommand { Name = "Support" }))).Succeeded.Should().BeTrue();
            (await With(s => s.CreateAsync(Guid.Empty, new UserGroupCommand { Name = " support " }))).Outcome.Should().Be(UserGroupOutcome.DuplicateName);
        }

        [Fact]
        public async Task Create_RejectsUnknownMembers()
        {
            var result = await With(s => s.CreateAsync(Guid.Empty, new UserGroupCommand { Name = "G", MemberIds = new[] { Guid.NewGuid() } }));
            result.Outcome.Should().Be(UserGroupOutcome.Invalid);
        }

        [Fact]
        public async Task GroupGrantsPermissionsToMembersOnly()
        {
            var member = await AddUser("member");
            var other = await AddUser("other");
            var created = await With(s => s.CreateAsync(Guid.Empty, new UserGroupCommand
            {
                Name = "Readers", CanMarkMessagesRead = true, CanViewAllRecipients = true, MemberIds = new[] { member.Id },
            }));
            created.Succeeded.Should().BeTrue();

            (await Grants(member.Id)).Should().Be(new GroupGrants(true, false, true));
            (await Grants(other.Id)).Should().Be(default(GroupGrants));
        }

        [Fact]
        public async Task DisabledGroupGrantsNothing_AndPermissionsAreUnionOfGroups()
        {
            var user = await AddUser("u");
            var g1 = await With(s => s.CreateAsync(Guid.Empty, new UserGroupCommand { Name = "A", CanMarkMessagesRead = true, MemberIds = new[] { user.Id } }));
            var g2 = await With(s => s.CreateAsync(Guid.Empty, new UserGroupCommand { Name = "B", CanDeleteMessages = true, IsEnabled = false, MemberIds = new[] { user.Id } }));

            (await Grants(user.Id)).Should().Be(new GroupGrants(true, false, false));

            (await With(s => s.UpdateAsync(Guid.Empty, g2.Group.Id, new UserGroupCommand { IsEnabled = true }))).Succeeded.Should().BeTrue();
            (await Grants(user.Id)).Should().Be(new GroupGrants(true, true, false));

            (await With(s => s.UpdateAsync(Guid.Empty, g1.Group.Id, new UserGroupCommand { CanMarkMessagesRead = false }))).Succeeded.Should().BeTrue();
            (await Grants(user.Id)).Should().Be(new GroupGrants(false, true, false));
        }

        [Fact]
        public async Task DirectFlagsAndGroupGrantsAreCombined()
        {
            var user = await AddUser("u", mark: true);
            await With(s => s.CreateAsync(Guid.Empty, new UserGroupCommand { Name = "D", CanDeleteMessages = true, MemberIds = new[] { user.Id } }));

            await using var context = NewContext();
            var loaded = await context.AppUsers.SingleAsync(u => u.Id == user.Id);
            await UserGroupPermissions.ApplyAsync(context, loaded);
            loaded.EffectiveCanMarkMessagesRead.Should().BeTrue();
            loaded.EffectiveCanDeleteMessages.Should().BeTrue();
            loaded.EffectiveCanViewAllRecipients.Should().BeFalse();
        }

        [Fact]
        public async Task UpdateReplacesMembers_AndRemovedMemberLosesGrant()
        {
            var a = await AddUser("a");
            var b = await AddUser("b");
            var g = await With(s => s.CreateAsync(Guid.Empty, new UserGroupCommand { Name = "G", CanDeleteMessages = true, MemberIds = new[] { a.Id } }));

            var updated = await With(s => s.UpdateAsync(Guid.Empty, g.Group.Id, new UserGroupCommand { MemberIds = new[] { b.Id } }));
            updated.Group.Members.Select(m => m.UserName).Should().Equal("b");
            (await Grants(a.Id)).CanDeleteMessages.Should().BeFalse();
            (await Grants(b.Id)).CanDeleteMessages.Should().BeTrue();
        }

        [Fact]
        public async Task Update_NotFound_AndRenameDuplicate()
        {
            (await With(s => s.UpdateAsync(Guid.Empty, 999, new UserGroupCommand { Name = "x" }))).Outcome.Should().Be(UserGroupOutcome.NotFound);
            await With(s => s.CreateAsync(Guid.Empty, new UserGroupCommand { Name = "One" }));
            var two = await With(s => s.CreateAsync(Guid.Empty, new UserGroupCommand { Name = "Two" }));
            (await With(s => s.UpdateAsync(Guid.Empty, two.Group.Id, new UserGroupCommand { Name = "ONE" }))).Outcome.Should().Be(UserGroupOutcome.DuplicateName);
        }

        [Fact]
        public async Task DeleteGroup_RemovesGrantButKeepsUsers()
        {
            var user = await AddUser("u");
            var g = await With(s => s.CreateAsync(Guid.Empty, new UserGroupCommand { Name = "G", CanDeleteMessages = true, MemberIds = new[] { user.Id } }));
            (await With(s => s.DeleteAsync(Guid.Empty, g.Group.Id))).Succeeded.Should().BeTrue();
            (await With(s => s.DeleteAsync(Guid.Empty, g.Group.Id))).Outcome.Should().Be(UserGroupOutcome.NotFound);

            (await Grants(user.Id)).Should().Be(default(GroupGrants));
            await using var context = NewContext();
            (await context.AppUsers.AnyAsync(u => u.Id == user.Id)).Should().BeTrue();
            (await context.UserGroupMembers.CountAsync()).Should().Be(0);
        }

        [Fact]
        public async Task DeletingUserRemovesMembership()
        {
            var user = await AddUser("u");
            var g = await With(s => s.CreateAsync(Guid.Empty, new UserGroupCommand { Name = "G", MemberIds = new[] { user.Id } }));
            await using (var context = NewContext())
            {
                context.AppUsers.Remove(await context.AppUsers.SingleAsync(u => u.Id == user.Id));
                await context.SaveChangesAsync();
            }

            (await With(s => s.GetAsync(g.Group.Id))).Members.Should().BeEmpty();
        }
    }
}
