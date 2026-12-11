using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Data
{
    /// <summary>Konfiguracja EF tabel <c>UserGroups</c> i <c>UserGroupMembers</c> (ADR-053). Jedna linia wpięcia w kontekście (ADR-001).</summary>
    internal static class UserGroupModelConfiguration
    {
        public const int NameMaxLength = 100;
        public const int DescriptionMaxLength = 500;

        public static void Apply(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<UserGroup>(b =>
            {
                b.Property(g => g.Name).HasMaxLength(NameMaxLength).IsRequired();
                b.Property(g => g.NormalizedName).HasMaxLength(NameMaxLength).IsRequired();
                b.Property(g => g.Description).HasMaxLength(DescriptionMaxLength);
                b.HasIndex(g => g.NormalizedName).IsUnique();
            });

            modelBuilder.Entity<UserGroupMember>(b =>
            {
                b.HasKey(m => new { m.GroupId, m.UserId });
                b.HasIndex(m => m.UserId);

                b.HasOne(m => m.Group)
                    .WithMany(g => g.Members)
                    .HasForeignKey(m => m.GroupId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();

                b.HasOne(m => m.User)
                    .WithMany()
                    .HasForeignKey(m => m.UserId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();
            });
        }
    }
}
