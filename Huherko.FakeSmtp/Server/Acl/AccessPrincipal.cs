using System;
using System.Collections.Generic;
using System.Linq;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Acl
{
    /// <summary>
    /// Niezmienna migawka tożsamości i reguł użytkownika, na podstawie której <see cref="IMessageAccessService"/>
    /// buduje filtr zakresu (etap 5c, ADR-005, ADR-022). Budowana z bazy (<see cref="IMessageAccessService.GetPrincipalAsync(System.Guid, System.Threading.CancellationToken)"/>);
    /// w etapach 6–9 źródłem identyfikatora będzie sesja Web, token API, IMAP albo POP3.
    /// </summary>
    public sealed class AccessPrincipal
    {
        private AccessPrincipal(Guid? userId, bool isAdministrator, IReadOnlyList<AccessRuleGroupSnapshot> rootGroups,
            bool canViewAllRecipients = false, IReadOnlyList<long> memberGroupIds = null)
        {
            UserId = userId;
            MemberGroupIds = memberGroupIds ?? Array.Empty<long>();
            IsAdministrator = isAdministrator;
            RootGroups = rootGroups;
            CanViewAllRecipients = isAdministrator || canViewAllRecipients;
            OwnRecipientAddresses = CollectRecipientAddresses(rootGroups);
        }

        /// <summary>
        /// O1 (ADR-037): czy principal widzi wszystkich odbiorców z koperty (w tym BCC). Administrator zawsze,
        /// User tylko z uprawnieniem <c>AppUser.CanViewAllRecipients</c> nadanym przez administratora.
        /// </summary>
        public bool CanViewAllRecipients { get; }

        /// <summary>
        /// Znormalizowane adresy z włączonych reguł <see cref="AccessRuleType.RECIPIENT_EMAIL"/> (wszystkie grupy):
        /// „własne” adresy użytkownika, które zawsze może zobaczyć wśród odbiorców koperty.
        /// </summary>
        public IReadOnlySet<string> OwnRecipientAddresses { get; }

        /// <summary>
        /// ADR-061: identyfikatory włączonych grup użytkowników, do których należy principal; służą do jawnych dostępów
        /// do wiadomości (<see cref="DbModel.MessageAccessGrant"/>) nadanych grupie.
        /// </summary>
        public IReadOnlyList<long> MemberGroupIds { get; }

        /// <summary>Kopia z nadanym uprawnieniem widoczności wszystkich odbiorców.</summary>
        public AccessPrincipal WithAllRecipientsVisible(bool canViewAllRecipients = true) =>
            new AccessPrincipal(UserId, IsAdministrator, RootGroups, canViewAllRecipients, MemberGroupIds);

        /// <summary>Kopia z ustawionymi grupami użytkowników, do których należy principal.</summary>
        public AccessPrincipal WithMemberGroups(IEnumerable<long> groupIds) =>
            new AccessPrincipal(UserId, IsAdministrator, RootGroups, CanViewAllRecipients, (groupIds ?? Enumerable.Empty<long>()).Distinct().ToArray());

        private static IReadOnlySet<string> CollectRecipientAddresses(IReadOnlyList<AccessRuleGroupSnapshot> groups)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            void Visit(AccessRuleGroupSnapshot group)
            {
                foreach (var rule in group.Rules ?? Array.Empty<AccessRuleSnapshot>())
                {
                    if (rule.Type == AccessRuleType.RECIPIENT_EMAIL && !AclObjects.IsReference(rule.Value))
                    {
                        string normalized = AccessRuleValueNormalizer.NormalizeOrNull(rule.Type, rule.Value);
                        if (normalized != null)
                        {
                            result.Add(normalized);
                        }
                    }
                }

                foreach (var child in group.ChildGroups ?? Array.Empty<AccessRuleGroupSnapshot>())
                {
                    Visit(child);
                }
            }

            foreach (var group in groups ?? Array.Empty<AccessRuleGroupSnapshot>())
            {
                Visit(group);
            }

            return result;
        }

        public Guid? UserId { get; }

        public bool IsAdministrator { get; }

        /// <summary>Grupy główne użytkownika (łączone przez OR). Puste = brak dostępu.</summary>
        public IReadOnlyList<AccessRuleGroupSnapshot> RootGroups { get; }

        /// <summary>Principal bez żadnego dostępu (nieznany, wyłączony albo bez roli).</summary>
        public static AccessPrincipal None { get; } = new AccessPrincipal(null, false, Array.Empty<AccessRuleGroupSnapshot>());

        public static AccessPrincipal Administrator(Guid userId) =>
            new AccessPrincipal(userId, true, Array.Empty<AccessRuleGroupSnapshot>());

        public static AccessPrincipal User(Guid userId, IEnumerable<AccessRuleGroupSnapshot> rootGroups) =>
            new AccessPrincipal(userId, false, (rootGroups ?? Enumerable.Empty<AccessRuleGroupSnapshot>()).ToArray());

        /// <summary>Wygodny konstruktor dla jednej grupy OR (model v1).</summary>
        public static AccessPrincipal User(Guid userId, params AccessRuleSnapshot[] rules) =>
            User(userId, new[] { new AccessRuleGroupSnapshot(AccessRuleGroupOperator.Or, rules, Array.Empty<AccessRuleGroupSnapshot>()) });
    }

    /// <summary>Migawka grupy reguł (tylko włączone reguły i grupy).</summary>
    public sealed record AccessRuleGroupSnapshot(
        AccessRuleGroupOperator Operator,
        IReadOnlyList<AccessRuleSnapshot> Rules,
        IReadOnlyList<AccessRuleGroupSnapshot> ChildGroups);

    /// <summary>Migawka reguły; <see cref="Value"/> jest normalizowana ponownie przy budowie filtra.</summary>
    public sealed record AccessRuleSnapshot(AccessRuleType Type, string Value);
}
