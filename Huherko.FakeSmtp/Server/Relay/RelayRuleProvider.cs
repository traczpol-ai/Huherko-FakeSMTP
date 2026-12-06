using System.Collections.Generic;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Huherko.FakeSmtp.Data;

namespace Huherko.FakeSmtp.Server.Relay
{
    /// <summary>Źródło włączonych reguł relay w kolejności sprawdzania (ADR-048).</summary>
    public interface IRelayRuleProvider
    {
        IReadOnlyList<RelayRuleSnapshot> GetEnabledRules();
    }

    /// <summary>
    /// Reguły z bazy, czytane przy każdej próbie wysyłki (bez cache), więc zmiana w panelu działa od następnej
    /// wiadomości. Zapytanie jest wykonywane tylko wtedy, gdy relay jest włączony.
    /// </summary>
    public sealed class EfRelayRuleProvider : IRelayRuleProvider
    {
        private readonly IServiceScopeFactory scopeFactory;

        public EfRelayRuleProvider(IServiceScopeFactory scopeFactory)
        {
            this.scopeFactory = scopeFactory;
        }

        public IReadOnlyList<RelayRuleSnapshot> GetEnabledRules()
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FakeSmtpDbContext>();
            return db.RelayRules.AsNoTracking()
                .Where(r => r.IsEnabled)
                .Include(r => r.Conditions)
                .OrderBy(r => r.SortOrder).ThenBy(r => r.Id)
                .AsEnumerable()
                .Select(RelayRuleSnapshot.From)
                .ToList();
        }
    }

    /// <summary>Stała lista reguł (testy, brak bazy).</summary>
    public sealed class StaticRelayRuleProvider : IRelayRuleProvider
    {
        private readonly IReadOnlyList<RelayRuleSnapshot> rules;

        public StaticRelayRuleProvider(params RelayRuleSnapshot[] rules)
        {
            this.rules = rules ?? new RelayRuleSnapshot[0];
        }

        public IReadOnlyList<RelayRuleSnapshot> GetEnabledRules() => rules;
    }
}
