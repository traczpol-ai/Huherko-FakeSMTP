using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.DbModel.Projections;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NSubstitute;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>
    /// PERF-002: the counters are read in one pass. They have to agree with the lists that the user sees (same scope, folder and read rules),
    /// the number of queries must not grow with folders and mailboxes, and the wide message rows must not be read.
    /// </summary>
    public class MessageCountersTests : IDisposable
    {
        private const string Team = "team@example.com";
        private readonly AclWorld world = new();
        private AppUser admin;
        private AppUser alice;
        private AppUser bob;
        private AppUser stranger;

        public void Dispose() => world.Dispose();

        private async Task Seed()
        {
            admin = world.CreateUser("root", Role.AdministratorId);
            alice = world.CreateUser("alice", rules: (AccessRuleType.RECIPIENT_EMAIL, Team));
            bob = world.CreateUser("bob", rules: (AccessRuleType.RECIPIENT_EMAIL, Team));
            stranger = world.CreateUser("stranger");
            world.EnsureMailbox("Empty");
            foreach (AppUser user in new[] { admin, alice, bob, stranger })
            {
                await world.MailFoldersControllerFor(user).List(); // creates the system folders
            }

            var ids = new List<Guid>();
            for (int i = 0; i < 48; i++)
            {
                ids.Add(await world.AddMessage(new TestMessageSpec
                {
                    Subject = "m" + i,
                    Recipients = new[] { i % 4 == 3 ? "other@example.com" : Team },
                    Mailbox = i % 3 == 0 ? "Second" : "Default",
                    Folder = i % 5 == 0 ? MailboxFolder.SENT : MailboxFolder.INBOX,
                    IsUnread = i % 7 != 0,
                }));
            }

            using FakeSmtpDbContext context = world.NewContext();
            context.Messages.Single(m => m.Id == ids[1]).MailboxFolderId = null; // rows of old databases without a folder
            foreach (AppUser user in new[] { admin, alice })
            {
                List<UserFolder> folders = context.UserFolders.Where(f => f.UserId == user.Id).ToList();
                var custom = new UserFolder { Id = Guid.NewGuid(), UserId = user.Id, Name = "Projects", NormalizedName = "PROJECTS" };
                context.UserFolders.Add(custom);
                Guid Folder(UserFolderKind kind) => folders.Single(f => f.Kind == kind).Id;
                for (int i = 0; i < ids.Count; i++)
                {
                    if (i % 2 == 0)
                    {
                        context.UserMessageStates.Add(new UserMessageState
                        {
                            UserId = user.Id, MessageId = ids[i], IsRead = i % 6 == 0 ? null : i % 4 == 0, IsRemoved = i % 11 == 0,
                        });
                    }

                    var places = new List<Guid>();
                    if (i % 8 == 1) places.Add(custom.Id);
                    if (i % 16 == 1) places.Add(Folder(UserFolderKind.Inbox)); // a copy in two folders
                    if (i % 10 == 6) places.Add(Folder(UserFolderKind.Deleted));
                    if (i % 22 == 0) places.Add(Folder(UserFolderKind.Sent)); // also a message removed from the view
                    context.UserMessageFolders.AddRange(places.Distinct().Select(f => new UserMessageFolder { UserId = user.Id, MessageId = ids[i], FolderId = f }));
                }
            }

            context.SaveChanges();
        }

        private static async Task<IReadOnlyList<MailboxCountsProjection>> CountsOf(FakeSmtpDbContext context, AppUser user)
        {
            var access = new MessageAccessService(context);
            return new MessagesRepository(new ImmediateTaskQueue(), Substitute.For<INotificationsSender>(), context, access)
                .GetMessageCountsInScope(await access.GetPrincipalAsync(user.Id));
        }

        [Fact]
        public async Task Counters_AgreeWithTheLists_ForEveryMailboxAndFolder()
        {
            await Seed();
            foreach (AppUser user in new[] { admin, alice, bob })
            {
                using FakeSmtpDbContext context = world.NewContext();
                IReadOnlyList<MailboxCountsProjection> counts = await CountsOf(context, user);
                counts.Select(c => c.Name).Should().Equal(user == admin ? new[] { "Default", "Empty", "Second" } : new[] { "Default", "Second" });

                var access = new MessageAccessService(context);
                AccessPrincipal principal = await access.GetPrincipalAsync(user.Id);
                List<UserFolder> folders = context.UserFolders.Where(f => f.UserId == user.Id).ToList();
                foreach (MailboxCountsProjection mailbox in counts)
                {
                    IQueryable<Message> scoped = access.ApplyScope(context.Messages, principal).Where(m => m.Mailbox.Name == mailbox.Name);
                    mailbox.Total.Should().Be(scoped.Count());
                    mailbox.Unread.Should().Be(scoped.Where(UserReadState.Unread(context, user.Id)).Count());
                    mailbox.Folders.Should().HaveCount(folders.Count);
                    foreach (UserFolder folder in folders)
                    {
                        IQueryable<Message> inFolder = scoped.Where(MessagesRepository.InUserFolder(user.Id, folder));
                        FolderCountsProjection actual = mailbox.Folders.Single(f => f.Name == folder.Name);
                        actual.Total.Should().Be(inFolder.Count(), "{0}: all in {1}/{2}", user.UserName, mailbox.Name, folder.Name);
                        actual.Unread.Should().Be(inFolder.Where(UserReadState.Unread(context, user.Id)).Count(), "{0}: unread in {1}/{2}", user.UserName, mailbox.Name, folder.Name);
                    }
                }
            }
        }

        [Fact]
        public async Task UserWithoutRules_GetsNoCounters()
        {
            await Seed();
            (await CountsOf(world.NewContext(), stranger)).Should().BeEmpty();
        }

        [Fact]
        public async Task Counters_ReadTheMessagesOnlyFromTheIndex_WithAFixedNumberOfQueries()
        {
            await Seed();
            foreach (AppUser user in new[] { admin, alice })
            {
                var recorder = new CommandRecorder();
                using var context = new FakeSmtpDbContext(new DbContextOptionsBuilder<FakeSmtpDbContext>(world.ContextOptions).AddInterceptors(recorder).Options);
                await CountsOf(context, user);

                List<RecordedCommand> onMessages = recorder.Commands.Where(c => c.Sql.Contains("FROM \"Messages\" AS")).ToList();
                onMessages.Should().HaveCount(2, "one query for the messages and one for the own placements, for any number of mailboxes and folders");
                string plan = Explain(context, onMessages[0]);
                plan.Should().Contain("SCAN m USING COVERING INDEX IX_Messages_Counters", "the plan was:\n" + plan);
            }
        }

        private static string Explain(DbContext context, RecordedCommand recorded)
        {
            context.Database.OpenConnection();
            using DbCommand command = context.Database.GetDbConnection().CreateCommand();
            command.CommandText = "EXPLAIN QUERY PLAN " + recorded.Sql;
            foreach ((string name, object value) in recorded.Parameters)
            {
                DbParameter parameter = command.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value;
                command.Parameters.Add(parameter);
            }

            using DbDataReader reader = command.ExecuteReader();
            var plan = new List<string>();
            while (reader.Read())
            {
                plan.Add(reader.GetString(3));
            }

            return string.Join("\n", plan);
        }

        private sealed record RecordedCommand(string Sql, List<(string Name, object Value)> Parameters);

        private sealed class CommandRecorder : DbCommandInterceptor
        {
            public List<RecordedCommand> Commands { get; } = new();

            public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
            {
                Commands.Add(new RecordedCommand(command.CommandText, command.Parameters.Cast<DbParameter>().Select(p => (p.ParameterName, p.Value)).ToList()));
                return result;
            }
        }
    }
}
