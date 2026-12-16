using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Diagnostics;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Retention;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Tests.Identity;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Audit
{
    /// <summary>Retencja wiadomości i audytu (etap 14, ADR-034).</summary>
    public class RetentionRunnerTests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();
        private readonly AccountServiceTests.ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));
        private readonly ServerOptions options = new ServerOptions { AuditRetentionDays = 0 };
        private readonly RetentionStatus status = new RetentionStatus();
        private readonly ServiceProvider services;
        private readonly AuditLog audit;

        public RetentionRunnerTests()
        {
            audit = world.AuditLogFor(null, clock);
            var collection = new ServiceCollection();
            collection.AddScoped(_ => new FakeSmtpDbContext(world.ContextOptions));
            services = collection.BuildServiceProvider();
        }

        public void Dispose()
        {
            services.Dispose();
            world.Dispose();
        }

        private RetentionRunner Runner() =>
            new RetentionRunner(services.GetRequiredService<IServiceScopeFactory>(), new TestOptionsMonitor<ServerOptions>(options), audit, status, clock);

        private DateTime Now => clock.GetUtcNow().UtcDateTime;

        private Task<Guid> Message(string subject, double ageDays, int bodyBytes = 100) =>
            world.AddMessage(new TestMessageSpec
            {
                Subject = subject,
                Recipients = new[] { "someone@example.com" },
                ReceivedDate = Now.AddDays(-ageDays),
                HtmlBody = "<p>" + new string('x', bodyBytes) + "</p>",
            });

        private List<string> Subjects()
        {
            using var context = world.NewContext();
            return context.Messages.OrderBy(m => m.ReceivedDate).Select(m => m.Subject).ToList();
        }

        [Fact]
        public async Task DefaultSettings_KeepEverything()
        {
            options.AuditRetentionDays = 365;
            await Message("ancient", 5000);

            var result = await Runner().RunAsync("test");

            result.Succeeded.Should().BeTrue();
            Subjects().Should().Equal("ancient");
            world.AuditEvents().Should().BeEmpty("nothing was deleted");
            new ServerOptions().NumberOfMessagesToKeep.Should().Be(0, "count limit is off by default (ADR-034)");
            new ServerOptions().MessageRetentionDays.Should().Be(0);
            new ServerOptions().MessageRetentionOverflowAction.Should().Be(RetentionOverflowAction.WarnOnly);
        }

        [Fact]
        public async Task MessagesOlderThanRetention_AreDeleted_AndAuditedOnce()
        {
            options.MessageRetentionDays = 30;
            await Message("old-1", 45);
            await Message("old-2", 31);
            await Message("fresh", 29);

            var result = await Runner().RunAsync("test");

            result.MessagesDeletedByAge.Should().Be(2);
            Subjects().Should().Equal("fresh");
            var e = world.AuditEvents().Single();
            e.Action.Should().Be(AuditActions.MessagesPurgedByRetention);
            e.ActorName.Should().Be("system");
            var details = JsonDocument.Parse(e.DetailsJson).RootElement;
            details.GetProperty("deletedByAge").GetInt32().Should().Be(2);
            details.GetProperty("retentionDays").GetInt32().Should().Be(30);
            status.LastRun.Should().BeSameAs(result);
        }

        [Fact]
        public async Task StorageLimit_DeleteOldest_FreesSpaceFromTheOldest()
        {
            await Message("a", 10, 400_000);
            await Message("b", 9, 400_000);
            await Message("c", 8, 400_000);
            options.MessageRetentionMaxStorageMb = 1;
            options.MessageRetentionOverflowAction = RetentionOverflowAction.DeleteOldest;

            var result = await Runner().RunAsync("test");

            result.StorageOverLimit.Should().BeFalse();
            result.StorageBytes.Should().BeLessThanOrEqualTo(1024 * 1024);
            result.MessagesDeletedByStorage.Should().BeInRange(1, 2);
            Subjects().Should().NotContain("a").And.Contain("c", "the newest message is kept while the limit allows");
            Subjects().Should().HaveCount(3 - result.MessagesDeletedByStorage);
            world.AuditEvents().Select(e => e.Action).Should().Equal(AuditActions.MessagesPurgedByRetention);
        }

        [Fact]
        public async Task StorageLimit_WarnOnly_DeletesNothing_AndAuditsOnlyTheTransition()
        {
            await Message("a", 10, 700_000);
            await Message("b", 9, 700_000);
            options.MessageRetentionMaxStorageMb = 1;

            var first = await Runner().RunAsync("test");
            var runner = Runner();
            await runner.RunAsync("test");

            first.StorageOverLimit.Should().BeTrue();
            first.MessagesDeletedByStorage.Should().Be(0);
            Subjects().Should().Equal("a", "b");
            var e = world.AuditEvents().Single();
            e.Action.Should().Be(AuditActions.StorageLimitExceeded);
            e.Outcome.Should().Be("Failure");
        }

        [Fact]
        public async Task CountLimitDeletions_AreReportedInOneAuditEvent()
        {
            status.AddCountTrimmed(3);
            status.AddCountTrimmed(2);

            var result = await Runner().RunAsync("test");

            result.MessagesDeletedByCountLimit.Should().Be(5);
            status.PendingCountTrimmed.Should().Be(0);
            JsonDocument.Parse(world.AuditEvents().Single().DetailsJson).RootElement.GetProperty("deletedByCountLimit").GetInt32().Should().Be(5);
        }

        [Fact]
        public async Task AuditRetention_DeletesOldEntries_ThroughTheGate_AndRecordsThePurge()
        {
            options.AuditRetentionDays = 30;
            await audit.RecordAsync(new AuditEntry(AuditActions.Logout));
            clock.Advance(TimeSpan.FromDays(40));
            await audit.RecordAsync(new AuditEntry(AuditActions.UserUnlocked));

            var result = await Runner().RunAsync("manual", "admin");

            result.AuditEventsDeleted.Should().Be(1);
            var events = world.AuditEvents();
            events.Select(e => e.Action).Should().Equal(AuditActions.UserUnlocked, AuditActions.AuditPurgedByRetention);
            var details = JsonDocument.Parse(events[1].DetailsJson).RootElement;
            details.GetProperty("deleted").GetInt32().Should().Be(1);
            details.GetProperty("requestedBy").GetString().Should().Be("admin");

            // Bramka jest znowu zamknięta: zwykłe usunięcie dalej odrzucone.
            using var context = world.NewContext();
            Action delete = () => context.Database.ExecuteSqlRaw("DELETE FROM \"AuditEvents\"");
            delete.Should().Throw<SqliteException>().WithMessage("*append-only*");
        }

        [Fact]
        public async Task AuditRetention_AlsoPurgesTheMessageReadLog_AndRecordsThePurge()
        {
            options.AuditRetentionDays = 30;
            var read = new MessageReadEntry { Kind = "view", MessageCount = 1, ActorName = "old-reader", Channel = "Web" };
            await audit.RecordReadAsync(read);
            clock.Advance(TimeSpan.FromDays(40));
            await audit.RecordReadAsync(new MessageReadEntry { Kind = "view", MessageCount = 1, ActorName = "new-reader", Channel = "Web" });

            var result = await Runner().RunAsync("manual", "admin");

            result.MessageReadEventsDeleted.Should().Be(1);
            world.MessageReadEvents().Select(e => e.ActorName).Should().Equal("new-reader");
            var purge = world.AuditEvents().Single(e => e.Action == AuditActions.ReadLogPurgedByRetention);
            JsonDocument.Parse(purge.DetailsJson).RootElement.GetProperty("deleted").GetInt32().Should().Be(1);
        }

        [Fact]
        public async Task AuditRetention_BelowMinimum_IsClampedTo30Days()
        {
            options.AuditRetentionDays = 5;
            await audit.RecordAsync(new AuditEntry(AuditActions.Logout));
            clock.Advance(TimeSpan.FromDays(10));

            (await Runner().RunAsync("test")).AuditEventsDeleted.Should().Be(0);
            RetentionSettings.EffectiveAuditDays(options).Should().Be(30);
        }

        [Theory]
        [InlineData(-1, 0, "WarnOnly", 365, 0, "retention days")]
        [InlineData(3651, 0, "WarnOnly", 365, 0, "retention days")]
        [InlineData(0, -5, "WarnOnly", 365, 0, "storage limit")]
        [InlineData(0, 0, "Explode", 365, 0, "overflow action")]
        [InlineData(0, 0, "WarnOnly", 10, 0, "Audit log retention")]
        [InlineData(0, 0, "WarnOnly", 365, -1, "messages to keep")]
        public void InvalidSettings_AreRejected(int days, int storage, string action, int auditDays, int toKeep, string expected)
        {
            var server = new ApiModel.Server
            {
                MessageRetentionDays = days, MessageRetentionMaxStorageMb = storage, MessageRetentionOverflowAction = action,
                AuditRetentionDays = auditDays, NumberOfMessagesToKeep = toKeep,
            };
            RetentionSettings.Validate(server).Should().ContainEquivalentOf(expected);
        }

        [Fact]
        public void ValidSettings_AreAccepted()
        {
            RetentionSettings.Validate(new ApiModel.Server
            {
                MessageRetentionDays = 30, MessageRetentionMaxStorageMb = 500, MessageRetentionOverflowAction = "deleteoldest",
                AuditRetentionDays = 0, NumberOfMessagesToKeep = 0,
            }).Should().BeNull();
        }
    }

    /// <summary>Różnica ustawień w audycie: wartości tylko z białej listy, sekrety jako „changed” (etap 14).</summary>
    public class SettingsAuditDiffTests
    {
        private static ApiModel.Server Settings() => new()
        {
            Port = 25,
            RelayEnabled = false,
            RelayLogin = "relay-user",
            RelayPassword = "Relay-Secret-Value-1",
            CredentialsValidationExpression = "return true;",
            Users = new[] { new UserOptions { Username = "smtp1", Password = "Smtp-Secret-1" }, new UserOptions { Username = "smtp2", Password = "Smtp-Secret-2" } },
            MessageRetentionDays = 0,
        };

        [Fact]
        public void SecretsAndScripts_AreRecordedOnlyAsChanged()
        {
            var after = Settings();
            after.Port = 2525;
            after.RelayEnabled = true;
            after.RelayPassword = "Relay-Secret-Value-2";
            after.RelayLogin = "relay-user-2";
            after.CredentialsValidationExpression = "return false;";
            after.MessageRetentionDays = 7;
            after.Users = new[]
            {
                new UserOptions { Username = "smtp1", Password = "Smtp-Secret-1b" },
                new UserOptions { Username = "smtp3", Password = "Smtp-Secret-3" },
            };

            var diff = SettingsAuditDiff.Compute(Settings(), after);

            diff.ChangedFields.Should().BeEquivalentTo("Port", "RelayEnabled", "RelayPassword", "RelayLogin", "CredentialsValidationExpression",
                "MessageRetentionDays", "Users");
            diff.Changes.Should().Contain("Port: 25 → 2525").And.Contain("RelayEnabled: false → true").And.Contain("MessageRetentionDays: 0 → 7")
                .And.Contain("RelayPassword: changed").And.Contain("RelayLogin: changed").And.Contain("CredentialsValidationExpression: changed")
                .And.Contain("Users: changed");
            diff.AccountsAdded.Should().Equal("smtp3");
            diff.AccountsRemoved.Should().Equal("smtp2");
            diff.AccountsWithNewSecret.Should().Equal("smtp1");
            string all = string.Join("|", diff.Changes);
            all.Should().NotContain("Secret").And.NotContain("relay-user").And.NotContain("return");
        }

        [Fact]
        public void NoChanges_GiveEmptyDiff()
        {
            SettingsAuditDiff.Compute(Settings(), Settings()).HasChanges.Should().BeFalse();
        }

        [Fact]
        public void EveryServerProperty_IsClassified()
        {
            // Nowe pole ApiModel.Server trafia domyślnie do „tylko zmiana”; ta lista pilnuje, by nikt nie dodał do białej
            // listy wartości pola z sekretem.
            SettingsAuditDiff.ValueFields.Should().NotContain(f => f.Contains("Password") || f == "Users" || f.Contains("Expression") || f.Contains("Login") || f.Contains("HtmlValidateConfig"));
        }
    }

    /// <summary>API audytu: tylko administrator, filtry, walidacja, eksport CSV (etap 14).</summary>
    public class AdminAuditApiTests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();

        public void Dispose() => world.Dispose();

        private AdminAuditController Controller(AppUser admin)
        {
            var http = AclWorld.HttpContextFor(admin);
            return new AdminAuditController(new AuditReader(world.NewContext()), world.AuditLogFor(http))
            {
                ControllerContext = new ControllerContext { HttpContext = http },
            };
        }

        [Fact]
        public void Controllers_AreAdminOnly_AndAuditHasNoWriteEndpoints()
        {
            foreach (var type in new[] { typeof(AdminAuditController), typeof(AdminDiagnosticsController), typeof(AdminMessageReadLogController) })
            {
                type.GetCustomAttributes<AuthorizeAttribute>().Single().Policy.Should().Be(AppAuth.AdminOnlyPolicy);
            }

            typeof(AdminAuditController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .SelectMany(m => m.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>())
                .SelectMany(a => a.HttpMethods).Distinct().Should().Equal("GET");
            typeof(AdminMessageReadLogController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .SelectMany(m => m.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>())
                .SelectMany(a => a.HttpMethods).Distinct().Should().Equal("GET");
            // Writers only (audit events and message reads, ADR-088): no read, update or delete method.
            typeof(IAuditLog).GetMethods().Select(m => m.Name).Should().BeEquivalentTo(nameof(IAuditLog.RecordAsync), nameof(IAuditLog.RecordReadAsync));
        }

        [Fact]
        public async Task Search_FiltersAndPagesNewestFirst()
        {
            var admin = world.CreateUser("admin", Role.AdministratorId);
            var log = world.AuditLogFor(AclWorld.HttpContextFor(admin));
            for (int i = 0; i < 5; i++)
            {
                await log.RecordAsync(new AuditEntry(AuditActions.UserUnlocked).Target(AuditTargets.User, i, "user" + i));
            }

            await log.RecordAsync(new AuditEntry(AuditActions.LoginFailed, AuditOutcome.Failure) { ActorUnknown = true });

            var page = (await Controller(admin).Search(new AuditSearchQuery { Category = "user", Page = 1, PageSize = 2 })).Value;
            page.Total.Should().Be(5);
            page.Items.Select(i => i.TargetName).Should().Equal("user4", "user3");

            var failures = (await Controller(admin).Search(new AuditSearchQuery { Outcome = "Failure" })).Value;
            failures.Items.Single().Action.Should().Be(AuditActions.LoginFailed);

            var byActor = (await Controller(admin).Search(new AuditSearchQuery { Actor = "ADM", Target = "user2" })).Value;
            byActor.Items.Single().TargetName.Should().Be("user2");
            byActor.Items.Single().Details.Should().BeNull();
        }

        [Fact]
        public async Task Search_RejectsInvalidQuery()
        {
            var admin = world.CreateUser("admin", Role.AdministratorId);
            var result = await Controller(admin).Search(new AuditSearchQuery { PageSize = 1000, Category = "nope", Action = "x.y" });
            var errors = (ValidationProblemDetails)((BadRequestObjectResult)result.Result).Value;
            errors.Errors.Keys.Should().BeEquivalentTo("pageSize", "category", "action");
        }

        [Fact]
        public async Task Export_EscapesFormulas_AndIsAudited()
        {
            var admin = world.CreateUser("admin", Role.AdministratorId);
            await world.AuditLogFor(AclWorld.HttpContextFor(admin))
                .RecordAsync(new AuditEntry(AuditActions.UserCreated).Target(AuditTargets.User, "1", "=HYPERLINK(\"http://evil\")"));

            var file = (FileContentResult)await Controller(admin).Export(new AuditSearchQuery());

            file.ContentType.Should().StartWith("text/csv");
            string csv = Encoding.UTF8.GetString(file.FileContents);
            csv.Should().Contain("\"'=HYPERLINK(\"\"http://evil\"\")\"");
            csv.Split("\r\n")[0].Should().StartWith("﻿Id,TimestampUtc,Category,Action");
            world.AuditEvents().Last().Action.Should().Be(AuditActions.AuditExported);
            AuditReader.Csv("+1").Should().Be("\"'+1\"");
            AuditReader.Csv("plain").Should().Be("\"plain\"");
        }
    }

    /// <summary>Diagnostyka administratora (etap 14, ADR-034).</summary>
    public class DiagnosticsServiceTests : IDisposable
    {
        private readonly AclWorld world = new AclWorld();

        public void Dispose() => world.Dispose();

        [Fact]
        public async Task Report_ContainsCountsRetentionAndWarnings_WithoutSecrets()
        {
            world.CreateUser("admin", Role.AdministratorId);
            var locked = world.CreateUser("bob");
            world.UpdateUser(locked.Id, u => u.LockoutEnd = DateTime.UtcNow.AddMinutes(10));
            await world.AddMessage("one", new[] { "a@example.com" });
            var audit = world.AuditLogFor();
            await audit.RecordAsync(new AuditEntry(AuditActions.LoginFailed, AuditOutcome.Failure));
            var status = new RetentionStatus();
            status.LastRun = new RetentionRunResult { StartedAt = DateTime.UtcNow, Trigger = "schedule", Error = "disk full" };
            var options = new ServerOptions { MessageRetentionMaxStorageMb = 0, AuditRetentionDays = 0, Pop3AllowAnonymous = true };
            var relay = new RelayOptions { Enabled = true, Password = "Relay-Secret-Value-9" };

            using var context = world.NewContext();
            var report = await new DiagnosticsService(context, new TestOptionsMonitor<ServerOptions>(options),
                new TestOptionsMonitor<RelayOptions>(relay), status, audit).GetReportAsync();

            report.Data.Messages.Should().Be(1);
            report.Data.Users.Should().Be(2);
            report.Data.Administrators.Should().Be(1);
            report.Data.LockedOutUsers.Should().Be(1);
            report.Data.MessageStorageBytes.Should().BeGreaterThan(0);
            report.Audit.Events.Should().Be(1);
            report.Audit.FailedLoginsLast24h.Should().Be(1);
            report.Database.InMemory.Should().BeTrue();
            report.Database.PendingMigrations.Should().Be(0);
            report.Retention.LastRun.Error.Should().Be("disk full");
            report.Warnings.Should().Contain(w => w.Contains("locked out"))
                .And.Contain(w => w.Contains("retention run failed"))
                .And.Contain(w => w.Contains("relay"))
                .And.Contain(w => w.Contains("POP3"))
                .And.Contain(w => w.Contains("Audit log retention is disabled"));
            JsonSerializer.Serialize(report).Should().NotContain("Relay-Secret-Value-9");

            var check = await new DiagnosticsService(context, new TestOptionsMonitor<ServerOptions>(options),
                new TestOptionsMonitor<RelayOptions>(relay), status, audit).QuickCheckAsync();
            check.Ok.Should().BeTrue();
        }
    }
}
