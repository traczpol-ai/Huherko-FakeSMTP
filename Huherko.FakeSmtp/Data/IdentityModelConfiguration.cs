using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Data
{
    /// <summary>
    /// Konfiguracja EF dla użytkowników, ról i tokenów API (etap 3a) oraz stanu bootstrapu (etap 3b). Osobny plik,
    /// aby punkt wpięcia w <see cref="FakeSmtpDbContext"/> był jedną linią (ADR-001).
    /// </summary>
    internal static class IdentityModelConfiguration
    {
        public static void Apply(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Role>(b =>
            {
                b.Property(r => r.Id).ValueGeneratedNever();
                b.HasIndex(r => r.NormalizedName).IsUnique();
                b.HasData(
                    new Role
                    {
                        Id = Role.AdministratorId,
                        Name = Role.AdministratorName,
                        NormalizedName = Role.AdministratorName.ToUpperInvariant(),
                        Description = "Full access to all messages and the configuration",
                        IsSystem = true,
                    },
                    new Role
                    {
                        Id = Role.UserId,
                        Name = Role.UserName,
                        NormalizedName = Role.UserName.ToUpperInvariant(),
                        Description = "Access only to messages within the scope of the ACL rules",
                        IsSystem = true,
                    });
            });

            modelBuilder.Entity<AppUser>(b =>
            {
                b.HasIndex(u => u.NormalizedUserName).IsUnique();
                b.Ignore(u => u.IsAdministrator);
                b.HasOne(u => u.Role)
                    .WithMany(r => r.Users)
                    .HasForeignKey(u => u.RoleId)
                    .OnDelete(DeleteBehavior.Restrict)
                    .IsRequired();
            });

            modelBuilder.Entity<SystemState>(b =>
            {
                b.Property(s => s.Id).ValueGeneratedNever();
                b.HasData(new SystemState { Id = SystemState.SingletonId, BootstrapCompleted = false });
            });

            modelBuilder.Entity<ApiTokenSettings>(b =>
            {
                b.Property(s => s.Id).ValueGeneratedNever();
            });

            modelBuilder.Entity<PasskeySettings>(b =>
            {
                b.Property(s => s.Id).ValueGeneratedNever();
            });

            modelBuilder.Entity<ApiToken>(b =>
            {
                b.HasIndex(t => t.TokenHash).IsUnique();
                b.HasIndex(t => t.TokenPrefix);
                b.HasOne(t => t.User)
                    .WithMany(u => u.ApiTokens)
                    .HasForeignKey(t => t.UserId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();
            });

            // ADR-076: passkeys (WebAuthn) kont lokalnych; usunięcie konta usuwa jego passkeys.
            modelBuilder.Entity<UserPasskey>(b =>
            {
                b.HasIndex(k => k.CredentialId).IsUnique();
                b.HasIndex(k => k.UserId);
                b.HasOne(k => k.User)
                    .WithMany()
                    .HasForeignKey(k => k.UserId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();
            });

            // O8 (ADR-038): sesje Web po stronie serwera; usunięcie konta usuwa jego sesje.
            modelBuilder.Entity<WebSession>(b =>
            {
                b.HasIndex(s => s.UserId);
                b.HasOne(s => s.User)
                    .WithMany()
                    .HasForeignKey(s => s.UserId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();
            });
        }
    }
}
