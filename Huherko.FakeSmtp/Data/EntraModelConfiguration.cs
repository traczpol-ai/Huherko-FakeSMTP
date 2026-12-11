using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Data
{
    /// <summary>Konfiguracja EF tabel <c>EntraSettings</c> i <c>UserExternalIdentities</c> (ADR-063).</summary>
    internal static class EntraModelConfiguration
    {
        public static void Apply(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<EntraSettings>(b =>
            {
                b.Property(s => s.Id).ValueGeneratedNever();
                b.Property(s => s.TenantId).HasMaxLength(64);
                b.Property(s => s.ClientId).HasMaxLength(64);
                b.Property(s => s.Scopes).HasMaxLength(200).IsRequired();
                b.Property(s => s.RedirectUri).HasMaxLength(500);
            });

            modelBuilder.Entity<UserExternalIdentity>(b =>
            {
                b.Property(i => i.TenantId).HasMaxLength(64).IsRequired();
                b.Property(i => i.ObjectId).HasMaxLength(64);
                b.Property(i => i.ExpectedUpn).HasMaxLength(256);
                b.HasIndex(i => new { i.TenantId, i.ObjectId }).IsUnique();
                b.HasIndex(i => i.UserId).IsUnique();

                b.HasOne(i => i.User)
                    .WithMany()
                    .HasForeignKey(i => i.UserId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();
            });
        }
    }
}
