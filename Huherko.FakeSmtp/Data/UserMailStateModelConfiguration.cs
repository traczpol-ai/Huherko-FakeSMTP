using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Data
{
    /// <summary>Konfiguracja EF tabel <c>UserFolders</c>, <c>UserMessageStates</c> i <c>UserMessageFolders</c> (ADR-058).</summary>
    internal static class UserMailStateModelConfiguration
    {
        public const int FolderNameMaxLength = 100;
        public const int CategoriesMaxLength = 500;

        public static void Apply(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<UserFolder>(b =>
            {
                b.Property(f => f.Name).HasMaxLength(FolderNameMaxLength).IsRequired();
                b.Property(f => f.NormalizedName).HasMaxLength(FolderNameMaxLength).IsRequired();
                b.HasIndex(f => new { f.UserId, f.ParentId });

                b.HasOne(f => f.User)
                    .WithMany()
                    .HasForeignKey(f => f.UserId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();

                b.HasOne(f => f.Parent)
                    .WithMany()
                    .HasForeignKey(f => f.ParentId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<MessageAccessGrant>(b =>
            {
                b.HasIndex(g => g.MessageId);
                b.HasIndex(g => g.UserId);
                b.HasIndex(g => g.UserGroupId);

                b.HasOne(g => g.Message)
                    .WithMany(m => m.AccessGrants)
                    .HasForeignKey(g => g.MessageId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();

                b.HasOne(g => g.User)
                    .WithMany()
                    .HasForeignKey(g => g.UserId)
                    .OnDelete(DeleteBehavior.Cascade);

                b.HasOne(g => g.UserGroup)
                    .WithMany()
                    .HasForeignKey(g => g.UserGroupId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<UserMailRule>(b =>
            {
                b.Property(r => r.Name).HasMaxLength(100).IsRequired();
                b.Property(r => r.ConditionsJson).IsRequired();
                b.Property(r => r.ActionsJson).IsRequired();
                b.HasIndex(r => new { r.UserId, r.Priority });

                b.HasOne(r => r.User)
                    .WithMany()
                    .HasForeignKey(r => r.UserId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();
            });

            modelBuilder.Entity<UserMessageState>(b =>
            {
                b.HasKey(s => new { s.UserId, s.MessageId });
                b.Property(s => s.Categories).HasMaxLength(CategoriesMaxLength);
                b.HasIndex(s => s.MessageId);

                b.HasOne(s => s.User)
                    .WithMany()
                    .HasForeignKey(s => s.UserId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();

                b.HasOne(s => s.Message)
                    .WithMany(m => m.UserStates)
                    .HasForeignKey(s => s.MessageId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();
            });

            modelBuilder.Entity<UserMessageFolder>(b =>
            {
                b.HasKey(f => new { f.UserId, f.MessageId, f.FolderId });
                b.HasIndex(f => f.MessageId);
                b.HasIndex(f => f.FolderId);

                b.HasOne(f => f.Message)
                    .WithMany(m => m.UserFolderLinks)
                    .HasForeignKey(f => f.MessageId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();

                b.HasOne(f => f.Folder)
                    .WithMany()
                    .HasForeignKey(f => f.FolderId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();
            });
        }
    }
}
