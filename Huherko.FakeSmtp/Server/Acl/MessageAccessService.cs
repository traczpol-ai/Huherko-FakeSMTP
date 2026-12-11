using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using LinqKit;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Identity;
using Serilog;

namespace Huherko.FakeSmtp.Server.Acl
{
    /// <summary>
    /// Centralny filtr zakresu wiadomości (ADR-005). Wszystkie ścieżki, które pokazują lub zmieniają wiadomości
    /// użytkownikowi (Web/API, SignalR, IMAP, POP3), mają przechodzić przez <see cref="ApplyScope"/>; podpięcie
    /// w etapach 6–9.
    /// </summary>
    public interface IMessageAccessService
    {
        /// <summary>Ładuje użytkownika i jego włączone reguły. Nieznany lub wyłączony użytkownik = <see cref="AccessPrincipal.None"/>.</summary>
        Task<AccessPrincipal> GetPrincipalAsync(Guid userId, CancellationToken cancellationToken = default);

        /// <summary>Predykat tłumaczony w całości na SQL. Administrator = prawda, brak reguł = fałsz.</summary>
        Expression<Func<Message, bool>> GetScopePredicate(AccessPrincipal principal);

        /// <summary>Zawęża zapytanie do zakresu principala. Kolejność wg ADR-005: scope → folder → wyszukiwanie → sort → stronicowanie.</summary>
        IQueryable<Message> ApplyScope(IQueryable<Message> query, AccessPrincipal principal);

        /// <summary>
        /// Principal zalogowanego użytkownika Web (claim NameIdentifier, etap 6). Brak tożsamości albo nieznany,
        /// wyłączony użytkownik = <see cref="AccessPrincipal.None"/>.
        /// </summary>
        Task<AccessPrincipal> GetPrincipalAsync(ClaimsPrincipal user, CancellationToken cancellationToken = default);

        /// <summary>
        /// Wiadomość po ID tylko w zakresie principala (ADR-005). Brak wiadomości i brak dostępu dają ten sam wynik
        /// (<c>null</c> → 404), więc wywołujący nie ujawnia istnienia cudzej wiadomości.
        /// </summary>
        Task<Message> GetAuthorizedMessageAsync(Guid id, AccessPrincipal principal, bool tracked = false, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Implementacja <see cref="IMessageAccessService"/> (etap 5c, ADR-022). Zasady:
    /// <list type="bullet">
    /// <item>Administrator widzi wszystko; User bez reguł, wyłączony albo nieznany nie widzi niczego (deny by default).</item>
    /// <item>Grupy główne użytkownika łączone przez OR; w grupie operator OR albo AND; pusta grupa = fałsz.</item>
    /// <item>Wartość pola oznaczona w <see cref="Message.AclDataGaps"/> jako brak nie jest dopasowywana przez reguły jej typu.</item>
    /// <item>Wiersze <see cref="MessageAclDataSource.Pending"/> (jeszcze bez backfillu) są dla User niewidoczne.</item>
    /// <item>Reguła z wartością, której nie da się znormalizować, nie dopasowuje niczego (i jest logowana).</item>
    /// </list>
    /// </summary>
    public class MessageAccessService : IMessageAccessService
    {
        private readonly FakeSmtpDbContext dbContext;
        private readonly ILogger log = Log.ForContext<MessageAccessService>();

        public MessageAccessService(FakeSmtpDbContext dbContext)
        {
            this.dbContext = dbContext;
        }

        public async Task<AccessPrincipal> GetPrincipalAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            var user = await dbContext.AppUsers.AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => new { u.Id, u.IsEnabled, u.RoleId, u.CanViewAllRecipients })
                .SingleOrDefaultAsync(cancellationToken);

            if (user == null || !user.IsEnabled)
            {
                return AccessPrincipal.None;
            }

            if (user.RoleId == Role.AdministratorId)
            {
                return AccessPrincipal.Administrator(user.Id);
            }

            if (user.RoleId != Role.UserId)
            {
                return AccessPrincipal.None;
            }

            // ADR-056: reguły własne oraz reguły włączonych grup użytkowników, do których należy (łączone przez OR).
            var memberGroupIds = await dbContext.UserGroupMembers.AsNoTracking()
                .Where(m => m.UserId == userId && m.Group.IsEnabled).Select(m => (long?)m.GroupId).ToListAsync(cancellationToken);
            var groups = await dbContext.AccessRuleGroups.AsNoTracking()
                .Where(g => (g.UserId == userId || memberGroupIds.Contains(g.UserGroupId)) && g.IsEnabled)
                .Select(g => new
                {
                    g.Id,
                    g.ParentGroupId,
                    g.Operator,
                    Rules = g.Rules.Where(r => r.IsEnabled).Select(r => new AccessRuleSnapshot(r.Type, r.Value)).ToList(),
                })
                .ToListAsync(cancellationToken);

            var byParent = groups.ToLookup(g => g.ParentGroupId);

            AccessRuleGroupSnapshot Build(long id, HashSet<long> path)
            {
                var group = groups.Single(g => g.Id == id);
                var children = byParent[id]
                    .Where(c => path.Add(c.Id))
                    .Select(c => Build(c.Id, path))
                    .ToArray();
                return new AccessRuleGroupSnapshot(group.Operator, group.Rules, children);
            }

            // Grupa podrzędna wyłączonej grupy nie jest grupą główną: wybieramy tylko te bez rodzica.
            var roots = (await AclObjectExpander.ExpandAsync(dbContext, byParent[null].Select(g => Build(g.Id, new HashSet<long> { g.Id })).ToArray(), cancellationToken)).ToArray();
            bool groupViewAll = await dbContext.UserGroupMembers.AsNoTracking()
                .AnyAsync(m => m.UserId == userId && m.Group.IsEnabled && m.Group.CanViewAllRecipients, cancellationToken);
            return AccessPrincipal.User(user.Id, roots).WithAllRecipientsVisible(user.CanViewAllRecipients || groupViewAll)
                .WithMemberGroups(memberGroupIds.Where(g => g.HasValue).Select(g => g.Value));
        }

        public Task<AccessPrincipal> GetPrincipalAsync(ClaimsPrincipal user, CancellationToken cancellationToken = default)
        {
            Guid? userId = AppAuth.GetUserId(user);
            return userId.HasValue && user.Identity?.IsAuthenticated == true
                ? GetPrincipalAsync(userId.Value, cancellationToken)
                : Task.FromResult(AccessPrincipal.None);
        }

        public Task<Message> GetAuthorizedMessageAsync(Guid id, AccessPrincipal principal, bool tracked = false, CancellationToken cancellationToken = default)
        {
            IQueryable<Message> source = tracked ? dbContext.Messages : dbContext.Messages.AsNoTracking();
            return ApplyScope(source, principal).SingleOrDefaultAsync(m => m.Id == id, cancellationToken);
        }

        public IQueryable<Message> ApplyScope(IQueryable<Message> query, AccessPrincipal principal)
        {
            ArgumentNullException.ThrowIfNull(query);
            return query.Where(GetScopePredicate(principal));
        }

        public Expression<Func<Message, bool>> GetScopePredicate(AccessPrincipal principal)
        {
            Expression<Func<Message, bool>> acl = GetAclPredicate(principal);
            if (principal == null || principal.UserId == null)
            {
                return acl;
            }

            // ADR-058: wiadomość usunięta z indywidualnego widoku (drugie usunięcie) znika tylko temu użytkownikowi.
            Guid uid = principal.UserId.Value;
            return PredicateBuilder.New<Message>(m => !m.UserStates.Any(st => st.UserId == uid && st.IsRemoved)).And(acl);
        }

        private Expression<Func<Message, bool>> GetAclPredicate(AccessPrincipal principal)
        {
            if (principal == null || principal.UserId == null)
            {
                return m => false;
            }

            if (principal.IsAdministrator)
            {
                return m => true;
            }

            ExpressionStarter<Message> any = PredicateBuilder.New<Message>(false);
            foreach (AccessRuleGroupSnapshot group in principal.RootGroups)
            {
                Expression<Func<Message, bool>> groupPredicate = BuildGroup(group);
                if (groupPredicate != null)
                {
                    any = any.Or(groupPredicate);
                }
            }

            // ADR-061: jawny dostęp (import) dla użytkownika albo jego grupy; niezależny od reguł po odbiorcach.
            Guid uid = principal.UserId.Value;
            long[] groupIds = principal.MemberGroupIds.ToArray();
            Expression<Func<Message, bool>> grants = m => m.AccessGrants.Any(g => g.UserId == uid || (g.UserGroupId != null && groupIds.Contains(g.UserGroupId.Value)));

            if (!any.IsStarted)
            {
                return grants;
            }

            Expression<Func<Message, bool>> rules = any;
            Expression<Func<Message, bool>> byRules = PredicateBuilder.New<Message>(m => m.AclDataSource != MessageAclDataSource.Pending && m.AclDataSource != MessageAclDataSource.Restricted).And(rules);
            return PredicateBuilder.New<Message>(byRules).Or(grants);
        }

        /// <summary>Zwraca <c>null</c>, gdy grupa nie może niczego dopasować.</summary>
        private Expression<Func<Message, bool>> BuildGroup(AccessRuleGroupSnapshot group)
        {
            var parts = new List<Expression<Func<Message, bool>>>();
            bool hasUnmatchable = false;

            foreach (AccessRuleSnapshot rule in group.Rules ?? Array.Empty<AccessRuleSnapshot>())
            {
                var predicate = BuildRule(rule);
                if (predicate == null)
                {
                    hasUnmatchable = true;
                }
                else
                {
                    parts.Add(predicate);
                }
            }

            foreach (AccessRuleGroupSnapshot child in group.ChildGroups ?? Array.Empty<AccessRuleGroupSnapshot>())
            {
                var predicate = BuildGroup(child);
                if (predicate == null)
                {
                    hasUnmatchable = true;
                }
                else
                {
                    parts.Add(predicate);
                }
            }

            if (group.Operator == AccessRuleGroupOperator.And)
            {
                // AND z członem, który nie może niczego dopasować (albo pusty AND) = fałsz.
                if (hasUnmatchable || parts.Count == 0)
                {
                    return null;
                }

                ExpressionStarter<Message> all = PredicateBuilder.New<Message>(true);
                foreach (var part in parts)
                {
                    all = all.And(part);
                }

                return all;
            }

            if (parts.Count == 0)
            {
                return null;
            }

            ExpressionStarter<Message> or = PredicateBuilder.New<Message>(false);
            foreach (var part in parts)
            {
                or = or.Or(part);
            }

            return or;
        }

        private Expression<Func<Message, bool>> BuildRule(AccessRuleSnapshot rule)
        {
            string value = AclObjects.IsReference(rule.Value) ? null : AccessRuleValueNormalizer.NormalizeOrNull(rule.Type, rule.Value);
            if (value == null)
            {
                log.Warning("Reguła ACL typu {type} ma niepoprawną wartość i nie dopasowuje żadnej wiadomości", rule.Type);
                return null;
            }

            return RulePredicate(rule.Type, value);
        }

        /// <summary>
        /// Predykat jednej reguły dla wartości już znormalizowanej przez <see cref="AccessRuleValueNormalizer"/>,
        /// tłumaczony w całości na SQL i respektujący <see cref="Message.AclDataGaps"/>. Używany też przez
        /// wyszukiwanie zaawansowane (etap 7) dla Source IP i listenera, żeby oba miejsca miały tę samą semantykę.
        /// </summary>
        public static Expression<Func<Message, bool>> RulePredicate(AccessRuleType type, string value)
        {
            switch (type)
            {
                case AccessRuleType.RECIPIENT_EMAIL:
                    return m => (m.AclDataGaps & MessageAclDataGaps.EnvelopeRecipients) == 0
                        && m.Recipients.Any(r => r.NormalizedAddress == value && r.IsDelivered);

                case AccessRuleType.ENVELOPE_SENDER:
                    return m => (m.AclDataGaps & MessageAclDataGaps.EnvelopeSender) == 0
                        && m.EnvelopeFrom == value;

                case AccessRuleType.HEADER_FROM:
                    return m => (m.AclDataGaps & MessageAclDataGaps.HeaderFrom) == 0
                        && m.HeaderFrom == value;

                case AccessRuleType.SENDER_DOMAIN:
                    return m => ((m.AclDataGaps & MessageAclDataGaps.EnvelopeSender) == 0 && m.EnvelopeFromDomain == value)
                        || ((m.AclDataGaps & MessageAclDataGaps.HeaderFrom) == 0 && m.HeaderFromDomain == value);

                case AccessRuleType.SOURCE_IP:
                {
                    byte[] bytes = AclAddressNormalizer.IpToBytes(AclAddressNormalizer.ParseIp(value));
                    return m => (m.AclDataGaps & MessageAclDataGaps.ClientAddress) == 0
                        && m.ClientAddressBytes == bytes;
                }

                case AccessRuleType.SOURCE_IP_SUBNET:
                {
                    IpByteRange range = AccessRuleValueNormalizer.ToByteRange(value);
                    byte[] start = range.Start;
                    byte[] end = range.End;
                    return m => (m.AclDataGaps & MessageAclDataGaps.ClientAddress) == 0
                        && m.ClientAddressBytes != null
                        && AclDbFunctions.BytesBetween(m.ClientAddressBytes, start, end);
                }

                case AccessRuleType.SMTP_LISTENER:
                {
                    AccessRuleValueNormalizer.TryParseListener(value, out SmtpListenerValue listener);
                    int port = listener.Port;
                    if (listener.Address == null)
                    {
                        return m => (m.AclDataGaps & MessageAclDataGaps.LocalEndpoint) == 0
                            && m.LocalPort == port;
                    }

                    string address = listener.Address;
                    return m => (m.AclDataGaps & MessageAclDataGaps.LocalEndpoint) == 0
                        && m.LocalPort == port && m.LocalAddress == address;
                }

                default:
                    return null;
            }
        }
    }
}
