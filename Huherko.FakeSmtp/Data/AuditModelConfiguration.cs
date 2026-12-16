using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Data
{
    /// <summary>Konfiguracja EF tabeli <c>AuditEvents</c> (etap 14, ADR-033). Jedna linia wpięcia w kontekście (ADR-001).</summary>
    internal static class AuditModelConfiguration
    {
        public const int CategoryMaxLength = 16;
        public const int ActionMaxLength = 64;
        public const int OutcomeMaxLength = 16;
        public const int NameMaxLength = 128;
        public const int ChannelMaxLength = 16;
        public const int IpMaxLength = 64;
        public const int TargetTypeMaxLength = 32;
        public const int TargetIdMaxLength = 64;
        public const int DetailsMaxLength = 16000;

        public static void Apply(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<AuditEvent>(b =>
            {
                b.ToTable("AuditEvents");
                b.Property(e => e.Id).ValueGeneratedOnAdd();
                b.Property(e => e.Category).HasMaxLength(CategoryMaxLength).IsRequired();
                b.Property(e => e.Action).HasMaxLength(ActionMaxLength).IsRequired();
                b.Property(e => e.Outcome).HasMaxLength(OutcomeMaxLength).IsRequired();
                b.Property(e => e.ActorName).HasMaxLength(NameMaxLength);
                b.Property(e => e.Channel).HasMaxLength(ChannelMaxLength);
                b.Property(e => e.SourceIp).HasMaxLength(IpMaxLength);
                b.Property(e => e.TargetType).HasMaxLength(TargetTypeMaxLength);
                b.Property(e => e.TargetId).HasMaxLength(TargetIdMaxLength);
                b.Property(e => e.TargetName).HasMaxLength(NameMaxLength);
                b.Property(e => e.DetailsJson).HasMaxLength(DetailsMaxLength);
                b.HasIndex(e => e.Timestamp);
                b.HasIndex(e => new { e.Category, e.Timestamp });
                b.HasIndex(e => new { e.Action, e.Timestamp });
                b.HasIndex(e => new { e.ActorUserId, e.Timestamp });
                b.HasIndex(e => new { e.TargetType, e.TargetId });
            });

            // ADR-088: osobny log odczytów wiadomości.
            modelBuilder.Entity<MessageReadEvent>(b =>
            {
                b.ToTable("MessageReadEvents");
                b.Property(e => e.Id).ValueGeneratedOnAdd();
                b.Property(e => e.ActorName).HasMaxLength(NameMaxLength);
                b.Property(e => e.Channel).HasMaxLength(ChannelMaxLength);
                b.Property(e => e.SourceIp).HasMaxLength(IpMaxLength);
                b.Property(e => e.Kind).HasMaxLength(ChannelMaxLength).IsRequired();
                b.Property(e => e.MessageId).HasMaxLength(TargetIdMaxLength);
                b.Property(e => e.Mailbox).HasMaxLength(256);
                b.Property(e => e.Folder).HasMaxLength(256);
                b.Property(e => e.FromAddress).HasMaxLength(256);
                b.Property(e => e.Subject).HasMaxLength(256);
                b.Property(e => e.DetailsJson).HasMaxLength(DetailsMaxLength);
                b.HasIndex(e => e.Timestamp);
                b.HasIndex(e => new { e.ActorUserId, e.Timestamp });
                b.HasIndex(e => e.MessageId);
            });
        }
    }
}
