using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Data
{
    /// <summary>Konfiguracja EF tabel <c>ExportJobs</c> i <c>ExportTemplates</c> (ADR-064).</summary>
    internal static class ExportModelConfiguration
    {
        public static void Apply(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ExportJob>(b =>
            {
                b.Property(j => j.Format).HasMaxLength(16).IsRequired();
                b.Property(j => j.RequestJson).IsRequired();
                b.Property(j => j.StoredFile).HasMaxLength(100);
                b.Property(j => j.FileName).HasMaxLength(200);
                b.Property(j => j.ContentType).HasMaxLength(100);
                b.HasIndex(j => new { j.UserId, j.CreatedAt });
                b.HasIndex(j => j.Status);

                b.HasOne(j => j.User)
                    .WithMany()
                    .HasForeignKey(j => j.UserId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();
            });

            modelBuilder.Entity<ExportTemplate>(b =>
            {
                b.Property(t => t.Name).HasMaxLength(100).IsRequired();
                b.Property(t => t.Format).HasMaxLength(16).IsRequired();
                b.Property(t => t.SettingsJson).IsRequired();
                b.HasIndex(t => t.UserId);

                b.HasOne(t => t.User)
                    .WithMany()
                    .HasForeignKey(t => t.UserId)
                    .OnDelete(DeleteBehavior.Cascade);
            });
        }
    }
}
