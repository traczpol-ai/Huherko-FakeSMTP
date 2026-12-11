using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Data
{
    /// <summary>Konfiguracja EF tabel <c>AclObjectGroups</c> i <c>AclObjectEntries</c> (ADR-055).</summary>
    internal static class AclObjectModelConfiguration
    {
        public const int NameMaxLength = 100;
        public const int DescriptionMaxLength = 500;
        public const int ValueMaxLength = 320;

        public static void Apply(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<AclObjectGroup>(b =>
            {
                b.Property(g => g.Name).HasMaxLength(NameMaxLength).IsRequired();
                b.Property(g => g.NormalizedName).HasMaxLength(NameMaxLength).IsRequired();
                b.Property(g => g.Description).HasMaxLength(DescriptionMaxLength);
                b.HasIndex(g => g.NormalizedName).IsUnique();
            });

            modelBuilder.Entity<AclObjectEntry>(b =>
            {
                b.Property(e => e.Value).HasMaxLength(ValueMaxLength).IsRequired();
                b.HasIndex(e => new { e.GroupId, e.Value }).IsUnique();
                b.HasOne(e => e.Group)
                    .WithMany(g => g.Entries)
                    .HasForeignKey(e => e.GroupId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();
            });
        }
    }
}
