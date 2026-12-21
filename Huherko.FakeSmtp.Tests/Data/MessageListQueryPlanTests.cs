using System;
using System.Linq;
using System.Linq.Dynamic.Core;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Tests.DBMigrations.Helpers;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Data
{
    /// <summary>
    /// PERF-001: the first page of the message list must be answered from the (MailboxFolderId, ReceivedDate, Id) index, without sorting the
    /// folder. A 24 h soak showed list latency growing linearly with the number of messages (20 ms to 2.8 s at 85,000) because the plan
    /// scanned and sorted every row (including body text) for each page.
    /// </summary>
    public class MessageListQueryPlanTests
    {
        [Fact]
        public void FirstPageOfTheList_IsServedFromAnIndex_WithoutSortingTheFolder()
        {
            using var sqlite = new SqliteInMemory();
            using var context = new FakeSmtpDbContext(sqlite.ContextOptions);
            var mailbox = new Mailbox { Name = "Default" };
            var folder = new MailboxFolder { Name = MailboxFolder.INBOX, Mailbox = mailbox };
            for (int i = 0; i < 50; i++)
            {
                context.Messages.Add(new Message
                {
                    Id = Guid.NewGuid(), From = "a@b.c", To = "d@e.f", Subject = "s" + i, ReceivedDate = new DateTime(2026, 1, 1).AddMinutes(i),
                    Data = new byte[10], BodyText = "x", Mailbox = mailbox, MailboxFolder = folder, HeaderRecipients = ",d@e.f,",
                });
            }

            context.SaveChanges();
            var repository = new MessagesRepository(Substitute.For<ITaskQueue>(), Substitute.For<INotificationsSender>(), context, new MessageAccessService(context));

            var admin = AccessPrincipal.Administrator(Guid.NewGuid());
            var ids = repository.GetMessageSummariesInScope(admin, "Default", MailboxFolder.INBOX)
                .OrderBy("ReceivedDate DESC, Id DESC")
                .Select(m => m.Id)
                .Skip(0).Take(20);

            string plan = ExplainQueryPlan(context, ids.ToQueryString());
            plan.Should().NotContain("TEMP B-TREE FOR ORDER BY", "the list order must come from the index; the plan was:\n" + plan);
            plan.Should().Contain("IX_Messages_MailboxFolderId_ReceivedDate_Id");
        }

        private static string ExplainQueryPlan(DbContext context, string queryString)
        {
            // ToQueryString lists the parameters as "-- @name='value' (DbType = ...)" comment lines; EXPLAIN needs literals.
            string sql = Regex.Replace(queryString, @"^--.*$", "", RegexOptions.Multiline);
            foreach (Match p in Regex.Matches(queryString, @"^-- (@\w+)='([^']*)'", RegexOptions.Multiline))
            {
                sql = sql.Replace(p.Groups[1].Value, "'" + p.Groups[2].Value + "'");
            }

            sql = Regex.Replace(sql, @"^\s*\.param.*$", "", RegexOptions.Multiline);
            var connection = context.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
            {
                connection.Open();
            }

            using var command = connection.CreateCommand();
            command.CommandText = "EXPLAIN QUERY PLAN " + sql;
            using var reader = command.ExecuteReader();
            var plan = new System.Text.StringBuilder();
            while (reader.Read())
            {
                plan.AppendLine(reader.GetString(3));
            }

            return plan.ToString();
        }
    }
}
