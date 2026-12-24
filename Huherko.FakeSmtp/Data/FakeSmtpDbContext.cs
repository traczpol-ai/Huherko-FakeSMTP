using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Namotion.Reflection;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Data
{
    public class FakeSmtpDbContext : DbContext
    {
        public FakeSmtpDbContext(DbContextOptions<FakeSmtpDbContext> options)
            : base(options)
        {

        }


        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            UtcDateTimeValueConverter.Apply(modelBuilder);

            modelBuilder.Entity<MessageRelay>()
                .HasOne(r => r.Message)
                .WithMany(x => x.Relays)
                .HasForeignKey(x => x.MessageId)
                .OnDelete(DeleteBehavior.Cascade)
                .IsRequired();

            // MailboxFolder relationships
            modelBuilder.Entity<Mailbox>()
                .HasMany<MailboxFolder>(m => m.MailboxFolders)
                .WithOne(f => f.Mailbox)
                .HasForeignKey(f => f.MailboxId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<MailboxFolder>()
                .HasMany<Message>(f => f.Messages)
                .WithOne(m => m.MailboxFolder)
                .HasForeignKey(m => m.MailboxFolderId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<MailboxFolder>()
                .HasIndex(f => new { f.MailboxId, f.Name })
                .IsUnique();

            // QA-O3 / PERF-001: the message list sorts by (ReceivedDate, Id) inside one folder. The list adds Id as a tie-break, so Id has to be
            // part of the index; without it SQLite scans and sorts the whole folder (and every wide row in it) for each page.
            modelBuilder.Entity<Message>()
                .HasIndex(m => new { m.MailboxFolderId, m.ReceivedDate, m.Id });

            // The indexes of the two foreign keys exist in every database (first migrations). EF leaves them out of the model when another index
            // starts with the same column; named here, the model stays equal to the database and to the migrations.
            modelBuilder.Entity<Message>().HasIndex(m => m.MailboxFolderId);
            modelBuilder.Entity<Message>().HasIndex("MailboxId");

            // PERF-001: the same list ordered inside one mailbox (all folders, per-user folder views).
            modelBuilder.Entity<Message>()
                .HasIndex("MailboxId", nameof(Message.ReceivedDate), nameof(Message.Id));

            // PERF-002: covering index for the total/unread counters used by the UI on every refresh. Besides the grouping columns it holds what the
            // access rules check first (AclDataSource, AclDataGaps) and Id for the per-user state, so the wide message rows are not read.
            modelBuilder.Entity<Message>()
                .HasIndex("MailboxId", nameof(Message.MailboxFolderId), nameof(Message.IsUnread), nameof(Message.AclDataSource), nameof(Message.AclDataGaps), nameof(Message.Id))
                .HasDatabaseName("IX_Messages_Counters");

            // Keep legacy relationship for backwards compatibility
            modelBuilder.Entity<Mailbox>()
                .HasMany<Message>()
                    .WithOne(m => m.Mailbox)
                    .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Message>()
                .HasOne<Session>(x => x.Session)
               .WithMany()
                .OnDelete(DeleteBehavior.SetNull);

            IdentityModelConfiguration.Apply(modelBuilder);
            MessageAclModelConfiguration.Apply(modelBuilder);
            AccessRuleModelConfiguration.Apply(modelBuilder);
            ListenerModelConfiguration.Apply(modelBuilder);
            AuditModelConfiguration.Apply(modelBuilder);
            RelayRuleModelConfiguration.Apply(modelBuilder); // ADR-048
            UserGroupModelConfiguration.Apply(modelBuilder); // ADR-053
            UserMailStateModelConfiguration.Apply(modelBuilder); // ADR-058
            EntraModelConfiguration.Apply(modelBuilder); // ADR-063
            ExportModelConfiguration.Apply(modelBuilder); // ADR-064
            AclObjectModelConfiguration.Apply(modelBuilder); // ADR-055

            base.OnModelCreating(modelBuilder);
        }

        public DbSet<MessageRelay> MessageRelays { get; set; }
        public DbSet<Message> Messages { get; set; }
        public DbSet<MessageRecipient> MessageRecipients { get; set; }
        public DbSet<Session> Sessions { get; set; }

        public DbSet<ImapState> ImapState { get; set; }

        public DbSet<Mailbox> Mailboxes { get; set; }
        public DbSet<MailboxFolder> MailboxFolders { get; set; }

        public DbSet<AppUser> AppUsers { get; set; }
        public DbSet<Role> Roles { get; set; }
        public DbSet<ApiToken> ApiTokens { get; set; }
        public DbSet<ApiTokenSettings> ApiTokenSettings { get; set; }
        public DbSet<PasskeySettings> PasskeySettings { get; set; }
        public DbSet<UserPasskey> UserPasskeys { get; set; }
        public DbSet<SystemState> SystemState { get; set; }
        public DbSet<AccessRuleGroup> AccessRuleGroups { get; set; }
        public DbSet<AccessRule> AccessRules { get; set; }
        public DbSet<Listener> Listeners { get; set; }
        public DbSet<AuditEvent> AuditEvents { get; set; }

        /// <summary>ADR-088: osobny log odczytów wiadomości.</summary>
        public DbSet<MessageReadEvent> MessageReadEvents { get; set; }
        public DbSet<WebSession> WebSessions { get; set; }
        public DbSet<AclObjectGroup> AclObjectGroups { get; set; }

        public DbSet<AclObjectEntry> AclObjectEntries { get; set; }

        public DbSet<RelayRule> RelayRules { get; set; }
        public DbSet<UserGroup> UserGroups { get; set; }
        public DbSet<UserGroupMember> UserGroupMembers { get; set; }
        public DbSet<UserFolder> UserFolders { get; set; }
        public DbSet<UserMessageState> UserMessageStates { get; set; }
        public DbSet<UserMailRule> UserMailRules { get; set; }
        public DbSet<EntraSettings> EntraSettings { get; set; }
        public DbSet<EntraTenant> EntraTenants { get; set; }
        public DbSet<ExportJob> ExportJobs { get; set; }
        public DbSet<ExportTemplate> ExportTemplates { get; set; }
        public DbSet<UserExternalIdentity> UserExternalIdentities { get; set; }
        public DbSet<MessageAccessGrant> MessageAccessGrants { get; set; }
        public DbSet<UserMessageFolder> UserMessageFolders { get; set; }
        public DbSet<RelayRuleCondition> RelayRuleConditions { get; set; }
    }
}