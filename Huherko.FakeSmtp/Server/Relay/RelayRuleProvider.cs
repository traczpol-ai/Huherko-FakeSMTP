using System;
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

        /// <summary>ADR-057: wpisy grup obiektów użytych w wyrażeniach reguł (jedno zapytanie, tylko gdy są odwołania).</summary>
        internal static RelayGroupResolver LoadGroups(FakeSmtpDbContext db, IEnumerable<DbModel.RelayRule> rules)
        {
            var names = rules.Select(RelayRuleSnapshot.EffectiveExpression)
                .SelectMany(Server.Relay.RelayExpression.References)
                .Select(r => DbModel.AclObjectGroup.NormalizeName(r.Substring(1))).Distinct().ToList();
            if (names.Count == 0)
            {
                return RelayGroupResolver.Empty;
            }

            var groups = db.AclObjectGroups.AsNoTracking().Where(g => names.Contains(g.NormalizedName))
                .Select(g => new { g.NormalizedName, g.Kind, Values = g.Entries.Select(e => e.Value).ToList() }).ToList();
            return new RelayGroupResolver(groups.ToDictionary(g => g.NormalizedName,
                g => (g.Kind, (IReadOnlyList<string>)g.Values), StringComparer.Ordinal));
        }

        public IReadOnlyList<RelayRuleSnapshot> GetEnabledRules()
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FakeSmtpDbContext>();
            var rules = db.RelayRules.AsNoTracking()
                .Where(r => r.IsEnabled)
                .Include(r => r.Conditions)
                .OrderBy(r => r.SortOrder).ThenBy(r => r.Id)
                .ToList();
            RelayGroupResolver groups = LoadGroups(db, rules);
            return rules.Select(r => RelayRuleSnapshot.From(r, groups)).ToList();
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
