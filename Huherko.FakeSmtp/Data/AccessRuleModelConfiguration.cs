using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;

namespace Huherko.FakeSmtp.Data
{
    /// <summary>
    /// Konfiguracja EF dla reguł ACL (etap 5c, ADR-022) i funkcji SQL używanych przez filtr zakresu. Osobny plik,
    /// aby punkt wpięcia w <see cref="FakeSmtpDbContext"/> był jedną linią (ADR-001).
    /// </summary>
    internal static class AccessRuleModelConfiguration
    {
        public static void Apply(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<AccessRuleGroup>(b =>
            {
                b.HasIndex(g => g.UserId);
                b.HasIndex(g => g.ParentGroupId);

                b.HasOne(g => g.User)
                    .WithMany()
                    .HasForeignKey(g => g.UserId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();

                b.HasOne(g => g.ParentGroup)
                    .WithMany(g => g.ChildGroups)
                    .HasForeignKey(g => g.ParentGroupId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired(false);
            });

            modelBuilder.Entity<AccessRule>(b =>
            {
                b.Property(r => r.Type).HasConversion<string>().HasMaxLength(32).IsRequired();
                b.Property(r => r.Value).HasMaxLength(AclAddressNormalizer.MaxLength).IsRequired();
                b.HasIndex(r => r.GroupId);

                b.HasOne(r => r.Group)
                    .WithMany(g => g.Rules)
                    .HasForeignKey(r => r.GroupId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();
            });

            AclDbFunctions.Register(modelBuilder);
        }
    }
}
