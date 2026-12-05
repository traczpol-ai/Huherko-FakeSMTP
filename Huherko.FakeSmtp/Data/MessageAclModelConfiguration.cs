using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;

namespace Huherko.FakeSmtp.Data
{
    /// <summary>
    /// Konfiguracja EF dla pól ACL wiadomości i tabeli <see cref="MessageRecipient"/> (etap 5a, ADR-021). Osobny plik,
    /// aby punkt wpięcia w <see cref="FakeSmtpDbContext"/> był jedną linią (ADR-001).
    /// </summary>
    internal static class MessageAclModelConfiguration
    {
        public static void Apply(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Message>(b =>
            {
                b.Property(m => m.EnvelopeFrom).HasMaxLength(AclAddressNormalizer.MaxLength);
                b.Property(m => m.EnvelopeFromDomain).HasMaxLength(255);
                b.Property(m => m.HeaderFrom).HasMaxLength(AclAddressNormalizer.MaxLength);
                b.Property(m => m.HeaderFromDomain).HasMaxLength(255);
                b.Property(m => m.MessageIdHeader).HasMaxLength(998);
                b.Property(m => m.HeaderCc).HasMaxLength(MessageAclDataBuilder.MaxHeaderCcLength); // etap 7
                b.Property(m => m.ClientAddress).HasMaxLength(45);
                b.Property(m => m.ClientAddressBytes).HasMaxLength(16);
                b.Property(m => m.ClientName).HasMaxLength(255);
                b.Property(m => m.LocalAddress).HasMaxLength(45);
                b.Property(m => m.AuthenticatedUser).HasMaxLength(255);

                // AclDataSource/AclDataGaps: kolumny NOT NULL, migracja nadaje istniejącym wierszom 0 = Pending/None.

                b.HasIndex(m => m.EnvelopeFrom);
                b.HasIndex(m => m.EnvelopeFromDomain);
                b.HasIndex(m => m.HeaderFrom);
                b.HasIndex(m => m.HeaderFromDomain);
                b.HasIndex(m => m.ClientAddressBytes);
                b.HasIndex(m => m.LocalPort);
                b.HasIndex(m => m.AclDataSource);

                b.HasMany(m => m.Recipients)
                    .WithOne()
                    .HasForeignKey(r => r.MessageId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();
            });

            modelBuilder.Entity<MessageRecipient>(b =>
            {
                b.Property(r => r.Address).IsRequired().HasMaxLength(AclAddressNormalizer.MaxLength);
                b.Property(r => r.NormalizedAddress).IsRequired().HasMaxLength(AclAddressNormalizer.MaxLength);
                b.Property(r => r.Domain).HasMaxLength(255);

                b.HasIndex(r => new { r.MessageId, r.Kind, r.NormalizedAddress }).IsUnique();
                b.HasIndex(r => new { r.NormalizedAddress, r.MessageId });
                b.HasIndex(r => new { r.Domain, r.MessageId });
            });
        }
    }
}
