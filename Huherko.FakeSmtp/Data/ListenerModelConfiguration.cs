using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Data
{
    /// <summary>Konfiguracja EF tabeli <c>Listeners</c> (etap 11a, ADR-030). Jedna linia wpięcia w kontekście (ADR-001).</summary>
    internal static class ListenerModelConfiguration
    {
        public const int NameMaxLength = 64;

        public static void Apply(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Listener>(b =>
            {
                b.Property(l => l.Name).HasMaxLength(NameMaxLength).IsRequired().UseCollation("NOCASE");
                b.Property(l => l.Protocol).HasMaxLength(8).IsRequired();
                b.Property(l => l.BindAddress).HasMaxLength(64).IsRequired();
                b.Property(l => l.TlsMode).HasConversion<string>().HasMaxLength(16).IsRequired();
                b.HasIndex(l => l.Name).IsUnique();
                b.HasIndex(l => new { l.Protocol, l.Port });
            });
        }
    }
}
