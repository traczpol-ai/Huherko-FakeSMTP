using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;

namespace Huherko.FakeSmtp.Data
{
    /// <summary>Konfiguracja EF tabel <c>RelayRules</c> i <c>RelayRuleConditions</c> (ADR-048). Jedna linia wpięcia w kontekście (ADR-001).</summary>
    internal static class RelayRuleModelConfiguration
    {
        public const int NameMaxLength = 100;
        public const int RedirectToMaxLength = 2000;
        public const int TargetHostMaxLength = 255;
        public const int CredentialMaxLength = 256;
        public const int ConditionExpressionMaxLength = 4000;

        public static void Apply(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<RelayRule>(b =>
            {
                b.Property(r => r.Name).HasMaxLength(NameMaxLength).IsRequired();
                b.Property(r => r.Action).HasConversion<string>().HasMaxLength(16).IsRequired();
                b.Property(r => r.Scope).HasConversion<string>().HasMaxLength(16).IsRequired();
                b.Property(r => r.RedirectTo).HasMaxLength(RedirectToMaxLength);
                b.Property(r => r.TargetHost).HasMaxLength(TargetHostMaxLength);
                b.Property(r => r.TargetTlsMode).HasMaxLength(32);
                b.Property(r => r.TargetLogin).HasMaxLength(CredentialMaxLength);
                b.Property(r => r.TargetPassword).HasMaxLength(CredentialMaxLength);
                b.Property(r => r.SenderAddress).HasMaxLength(320);
                b.Property(r => r.ConditionExpression).HasMaxLength(ConditionExpressionMaxLength);
                b.HasIndex(r => r.SortOrder);
            });

            modelBuilder.Entity<RelayRuleCondition>(b =>
            {
                b.Property(c => c.Type).HasConversion<string>().HasMaxLength(32).IsRequired();
                b.Property(c => c.Value).HasMaxLength(AclAddressNormalizer.MaxLength).IsRequired();
                b.HasIndex(c => c.RuleId);

                b.HasOne(c => c.Rule)
                    .WithMany(r => r.Conditions)
                    .HasForeignKey(c => c.RuleId)
                    .OnDelete(DeleteBehavior.Cascade)
                    .IsRequired();
            });
        }
    }
}
