using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Acl
{
    /// <summary>
    /// Odczyt, zapis i podgląd reguł dostępu użytkownika przez administratora (etap 10a, ADR-027).
    /// Zapis zastępuje całe drzewo grup i reguł użytkownika w jednej transakcji; wartości przechodzą przez
    /// <see cref="AccessRuleValueNormalizer"/>. Zakres nie jest nigdzie cache'owany (Web, IMAP i POP3 ładują reguły
    /// z bazy przy każdym żądaniu/poleceniu), więc zmiana działa od następnego żądania bez restartu.
    /// </summary>
    public interface IAccessRuleAdministrationService
    {
        /// <summary>Reguły użytkownika; <c>null</c> = użytkownik nie istnieje.</summary>
        Task<AccessRulesView> GetAsync(Guid userId, CancellationToken cancellationToken = default);

        /// <summary>Zastępuje wszystkie grupy i reguły użytkownika.</summary>
        Task<AccessRulesResult> ReplaceAsync(Guid actorId, Guid userId, AccessRulesInput input, CancellationToken cancellationToken = default);

        /// <summary>
        /// „Co widzi użytkownik”: liczby i ostatnie wiadomości w zakresie. <paramref name="proposed"/> = <c>null</c>
        /// liczy dla zapisanych reguł, w przeciwnym razie dla podanych (bez zapisu).
        /// </summary>
        Task<AccessRulesResult> PreviewAsync(Guid userId, AccessRulesInput proposed, CancellationToken cancellationToken = default);

        /// <summary>ADR-056: reguły grupy użytkowników; <c>null</c> = grupa nie istnieje.</summary>
        Task<AccessRulesView> GetForGroupAsync(long groupId, CancellationToken cancellationToken = default);

        /// <summary>ADR-056: zastępuje wszystkie reguły grupy użytkowników (te same zasady walidacji, wersji i audytu co dla użytkownika).</summary>
        Task<AccessRulesResult> ReplaceForGroupAsync(Guid actorId, long groupId, AccessRulesInput input, CancellationToken cancellationToken = default);
    }

    public enum AccessRulesOutcome
    {
        Succeeded,
        NotFound,
        Invalid,

        /// <summary>Reguły zmieniły się od odczytu (<see cref="AccessRulesInput.ExpectedVersion"/>).</summary>
        Conflict,
    }

    public sealed class AccessRulesResult
    {
        public AccessRulesOutcome Outcome { get; init; }

        /// <summary>Błędy walidacji: ścieżka pola (np. <c>rules[1].value</c>) → komunikaty.</summary>
        public IDictionary<string, string[]> Errors { get; init; } = new Dictionary<string, string[]>();

        public AccessRulesView Rules { get; init; }

        public AccessPreviewView Preview { get; init; }

        public bool Succeeded => Outcome == AccessRulesOutcome.Succeeded;
    }

    /// <summary>Wejście zapisu/podglądu. Albo <see cref="Rules"/> (jedna grupa główna OR, model v1), albo <see cref="Groups"/>.</summary>
    public sealed class AccessRulesInput
    {
        public string ExpectedVersion { get; set; }

        public List<AccessRuleInput> Rules { get; set; }

        public List<AccessRuleGroupInput> Groups { get; set; }
    }

    public sealed class AccessRuleGroupInput
    {
        /// <summary><c>OR</c> (domyślnie) albo <c>AND</c>.</summary>
        public string Operator { get; set; }

        public bool? IsEnabled { get; set; }

        public List<AccessRuleInput> Rules { get; set; }

        public List<AccessRuleGroupInput> Groups { get; set; }
    }

    public sealed class AccessRuleInput
    {
        /// <summary>Nazwa typu z ADR-006, np. <c>RECIPIENT_EMAIL</c> (bez rozróżniania wielkości liter).</summary>
        public string Type { get; set; }

        public string Value { get; set; }

        public bool? IsEnabled { get; set; }
    }

    public sealed class AccessRulesView
    {
        public Guid UserId { get; init; }
        public string UserName { get; init; }
        public string Role { get; init; }
        public bool IsEnabled { get; init; }

        /// <summary>Reguły mają znaczenie tylko dla roli User; Administrator widzi wszystko.</summary>
        public bool RulesApply { get; init; }

        /// <summary>
        /// Drzewo mieści się w prostym edytorze v1 (ADR-006): brak grup albo jedna włączona grupa główna OR bez
        /// grup podrzędnych.
        /// </summary>
        public bool IsSimple { get; init; }

        /// <summary>Skrót zawartości reguł; zapis z <c>expectedVersion</c> odrzuca zmiany nadpisujące cudzą edycję.</summary>
        public string Version { get; init; }

        public IReadOnlyList<AccessRuleGroupView> Groups { get; init; }
    }

    public sealed class AccessRuleGroupView
    {
        public long Id { get; init; }
        public string Operator { get; init; }
        public bool IsEnabled { get; init; }
        public IReadOnlyList<AccessRuleView> Rules { get; init; }
        public IReadOnlyList<AccessRuleGroupView> Groups { get; init; }
    }

    public sealed class AccessRuleView
    {
        public long Id { get; init; }
        public string Type { get; init; }
        public string Value { get; init; }
        public bool IsEnabled { get; init; }
    }

    public sealed class AccessPreviewView
    {
        /// <summary><c>All</c> (Administrator), <c>Rules</c> (User z regułami) albo <c>None</c> (konto wyłączone lub bez reguł).</summary>
        public string Access { get; init; }

        public bool AccountEnabled { get; init; }

        public int Total { get; init; }

        public int Unread { get; init; }

        public IReadOnlyList<AccessPreviewMailbox> Mailboxes { get; init; }

        /// <summary>Najnowsze wiadomości w zakresie (maks. <see cref="AccessRuleAdministrationService.PreviewSampleSize"/>).</summary>
        public IReadOnlyList<AccessPreviewMessage> Recent { get; init; }
    }

    public sealed class AccessPreviewMailbox
    {
        public string Name { get; init; }
        public int Total { get; init; }
    }

    public sealed class AccessPreviewMessage
    {
        public Guid Id { get; init; }
        public string Mailbox { get; init; }
        public DateTime ReceivedDate { get; init; }
        public string From { get; init; }
        public string DeliveredTo { get; init; }
        public string Subject { get; init; }
        public bool IsUnread { get; init; }
    }

    /// <inheritdoc />
    public class AccessRuleAdministrationService : IAccessRuleAdministrationService
    {
        public const int MaxRules = 200;
        public const int MaxGroups = 50;
        public const int MaxDepth = 4;
        public const int MaxValueLength = 1000;
        public const int PreviewSampleSize = 10;

        // Zapisy reguł są serializowane w procesie, żeby sprawdzenie wersji i zamiana drzewa były atomowe.
        private static readonly SemaphoreSlim WriteLock = new(1, 1);

        private readonly FakeSmtpDbContext dbContext;
        private readonly IMessageAccessService accessService;
        private readonly ILogger<AccessRuleAdministrationService> logger;
        private readonly IAuditLog audit;

        public AccessRuleAdministrationService(FakeSmtpDbContext dbContext, IMessageAccessService accessService,
            ILogger<AccessRuleAdministrationService> logger = null, IAuditLog audit = null)
        {
            this.audit = audit ?? NullAuditLog.Instance;
            this.dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
            this.accessService = accessService ?? throw new ArgumentNullException(nameof(accessService));
            this.logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<AccessRuleAdministrationService>.Instance;
        }

        public static IReadOnlyList<string> RuleTypeNames { get; } = Enum.GetNames<AccessRuleType>();

        public async Task<AccessRulesView> GetAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            var user = await LoadUserAsync(userId, cancellationToken);
            if (user == null)
            {
                return null;
            }

            List<AccessRuleGroup> groups = await LoadGroupsAsync(userId, cancellationToken);
            return ToView(user, groups);
        }

        public async Task<AccessRulesResult> ReplaceAsync(Guid actorId, Guid userId, AccessRulesInput input,
            CancellationToken cancellationToken = default)
        {
            var parsed = Parse(input);
            if (parsed.Errors.Count > 0)
            {
                return Invalid(parsed.Errors);
            }

            var referenceErrors = await ValidateReferencesAsync(parsed.Groups, cancellationToken);
            if (referenceErrors.Count > 0)
            {
                return Invalid(referenceErrors);
            }

            await WriteLock.WaitAsync(cancellationToken);
            try
            {
                var user = await LoadUserAsync(userId, cancellationToken);
                if (user == null)
                {
                    return new AccessRulesResult { Outcome = AccessRulesOutcome.NotFound };
                }

                await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
                List<AccessRuleGroup> existing = await dbContext.AccessRuleGroups
                    .Where(g => g.UserId == userId).Include(g => g.Rules).ToListAsync(cancellationToken);

                string currentVersion = ComputeVersion(existing);
                if (!string.IsNullOrEmpty(input.ExpectedVersion) && !string.Equals(input.ExpectedVersion, currentVersion, StringComparison.Ordinal))
                {
                    return new AccessRulesResult
                    {
                        Outcome = AccessRulesOutcome.Conflict,
                        Errors = new Dictionary<string, string[]>
                        {
                            ["expectedVersion"] = new[] { "Reguły zmieniły się od odczytu. Odśwież je i zapisz ponownie." },
                        },
                        Rules = ToView(user, existing),
                    };
                }

                List<string> before = DescribeRules(existing);

                // Usuwamy od liści, bo FK ParentGroupId nie może wskazywać usuniętej grupy w trakcie SaveChanges.
                dbContext.AccessRules.RemoveRange(existing.SelectMany(g => g.Rules));
                dbContext.AccessRuleGroups.RemoveRange(existing);
                await dbContext.SaveChangesAsync(cancellationToken);

                DateTime now = DateTime.UtcNow;
                foreach (ParsedGroup root in parsed.Groups)
                {
                    dbContext.AccessRuleGroups.Add(ToEntity(root, userId, null, null, now));
                }

                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                List<AccessRuleGroup> saved = await LoadGroupsAsync(userId, cancellationToken);
                logger.LogInformation(
                    "Administrator {ActorId} replaced access rules of user {UserId}: {GroupCount} groups, {RuleCount} rules",
                    actorId, userId, parsed.GroupCount, parsed.RuleCount);

                List<string> after = DescribeRules(saved);
                await audit.RecordAsync(new AuditEntry(AuditActions.AccessRulesReplaced)
                    .Actor(actorId == Guid.Empty ? null : actorId, null)
                    .Target(AuditTargets.User, userId, user.UserName)
                    .With("previousVersion", currentVersion)
                    .With("version", ComputeVersion(saved))
                    .With("groupCount", saved.Count)
                    .With("ruleCount", saved.Sum(g => g.Rules.Count))
                    .With("added", after.Except(before, StringComparer.Ordinal).ToList())
                    .With("removed", before.Except(after, StringComparer.Ordinal).ToList()));
                return new AccessRulesResult { Outcome = AccessRulesOutcome.Succeeded, Rules = ToView(user, saved) };
            }
            finally
            {
                WriteLock.Release();
            }
        }

        public async Task<AccessRulesView> GetForGroupAsync(long groupId, CancellationToken cancellationToken = default)
        {
            var group = await LoadUserGroupAsync(groupId, cancellationToken);
            if (group == null)
            {
                return null;
            }

            return ToView(group, await LoadGroupRulesAsync(groupId, cancellationToken));
        }

        public async Task<AccessRulesResult> ReplaceForGroupAsync(Guid actorId, long groupId, AccessRulesInput input,
            CancellationToken cancellationToken = default)
        {
            var parsed = Parse(input);
            if (parsed.Errors.Count > 0)
            {
                return Invalid(parsed.Errors);
            }

            var referenceErrors = await ValidateReferencesAsync(parsed.Groups, cancellationToken);
            if (referenceErrors.Count > 0)
            {
                return Invalid(referenceErrors);
            }

            await WriteLock.WaitAsync(cancellationToken);
            try
            {
                var group = await LoadUserGroupAsync(groupId, cancellationToken);
                if (group == null)
                {
                    return new AccessRulesResult { Outcome = AccessRulesOutcome.NotFound };
                }

                await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
                List<AccessRuleGroup> existing = await dbContext.AccessRuleGroups
                    .Where(g => g.UserGroupId == groupId).Include(g => g.Rules).ToListAsync(cancellationToken);

                string currentVersion = ComputeVersion(existing);
                if (!string.IsNullOrEmpty(input.ExpectedVersion) && !string.Equals(input.ExpectedVersion, currentVersion, StringComparison.Ordinal))
                {
                    return new AccessRulesResult
                    {
                        Outcome = AccessRulesOutcome.Conflict,
                        Errors = new Dictionary<string, string[]>
                        {
                            ["expectedVersion"] = new[] { "The rules have changed since they were read. Reload them and save again." },
                        },
                        Rules = ToView(group, existing),
                    };
                }

                List<string> before = DescribeRules(existing);
                dbContext.AccessRules.RemoveRange(existing.SelectMany(g => g.Rules));
                dbContext.AccessRuleGroups.RemoveRange(existing);
                await dbContext.SaveChangesAsync(cancellationToken);

                DateTime now = DateTime.UtcNow;
                foreach (ParsedGroup root in parsed.Groups)
                {
                    dbContext.AccessRuleGroups.Add(ToEntity(root, null, groupId, null, now));
                }

                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                List<AccessRuleGroup> saved = await LoadGroupRulesAsync(groupId, cancellationToken);
                logger.LogInformation(
                    "Administrator {ActorId} replaced access rules of user group {GroupId}: {GroupCount} groups, {RuleCount} rules",
                    actorId, groupId, parsed.GroupCount, parsed.RuleCount);

                List<string> after = DescribeRules(saved);
                await audit.RecordAsync(new AuditEntry(AuditActions.AccessRulesReplaced)
                    .Actor(actorId == Guid.Empty ? null : actorId, null)
                    .Target(AuditTargets.UserGroup, groupId, group.UserName)
                    .With("previousVersion", currentVersion)
                    .With("version", ComputeVersion(saved))
                    .With("groupCount", saved.Count)
                    .With("ruleCount", saved.Sum(g => g.Rules.Count))
                    .With("added", after.Except(before, StringComparer.Ordinal).ToList())
                    .With("removed", before.Except(after, StringComparer.Ordinal).ToList()));
                return new AccessRulesResult { Outcome = AccessRulesOutcome.Succeeded, Rules = ToView(group, saved) };
            }
            finally
            {
                WriteLock.Release();
            }
        }

        /// <summary>Grupa użytkowników jako <see cref="UserInfo"/> (Id puste, rola „Group”), żeby użyć wspólnego widoku.</summary>
        private Task<UserInfo> LoadUserGroupAsync(long groupId, CancellationToken cancellationToken) =>
            dbContext.UserGroups.AsNoTracking().Where(g => g.Id == groupId)
                .Select(g => new UserInfo(Guid.Empty, g.Name, Role.UserId, "Group", g.IsEnabled))
                .SingleOrDefaultAsync(cancellationToken);

        private Task<List<AccessRuleGroup>> LoadGroupRulesAsync(long groupId, CancellationToken cancellationToken) =>
            dbContext.AccessRuleGroups.AsNoTracking().Where(g => g.UserGroupId == groupId).Include(g => g.Rules)
                .OrderBy(g => g.Id).ToListAsync(cancellationToken);

        public async Task<AccessRulesResult> PreviewAsync(Guid userId, AccessRulesInput proposed, CancellationToken cancellationToken = default)
        {
            var user = await LoadUserAsync(userId, cancellationToken);
            if (user == null)
            {
                return new AccessRulesResult { Outcome = AccessRulesOutcome.NotFound };
            }

            AccessPrincipal principal;
            if (proposed == null)
            {
                principal = await accessService.GetPrincipalAsync(userId, cancellationToken);
            }
            else
            {
                var parsed = Parse(proposed);
                if (parsed.Errors.Count > 0)
                {
                    return Invalid(parsed.Errors);
                }

                var referenceErrors = await ValidateReferencesAsync(parsed.Groups, cancellationToken);
                if (referenceErrors.Count > 0)
                {
                    return Invalid(referenceErrors);
                }

                var snapshots = await AclObjectExpander.ExpandAsync(dbContext, parsed.Groups.Where(g => g.IsEnabled).Select(ToSnapshot).ToList(), cancellationToken);
                principal = !user.IsEnabled ? AccessPrincipal.None
                    : user.RoleId == Role.AdministratorId ? AccessPrincipal.Administrator(user.Id)
                    : user.RoleId == Role.UserId ? AccessPrincipal.User(user.Id, snapshots)
                    : AccessPrincipal.None;
            }

            return new AccessRulesResult
            {
                Outcome = AccessRulesOutcome.Succeeded,
                Preview = await BuildPreviewAsync(principal, user.IsEnabled, cancellationToken),
            };
        }

        private async Task<AccessPreviewView> BuildPreviewAsync(AccessPrincipal principal, bool accountEnabled, CancellationToken cancellationToken)
        {
            string access = principal.IsAdministrator ? "All" : principal.RootGroups.Count > 0 ? "Rules" : "None";
            IQueryable<Message> scoped = accessService.ApplyScope(dbContext.Messages.AsNoTracking(), principal);

            var mailboxes = await scoped.GroupBy(m => m.Mailbox.Name)
                .Select(g => new { Name = g.Key, Total = g.Count(), Unread = g.Count(m => m.IsUnread) })
                .ToListAsync(cancellationToken);

            List<AccessPreviewMessage> recent = await scoped
                .OrderByDescending(m => m.ReceivedDate).ThenByDescending(m => m.Id)
                .Take(PreviewSampleSize)
                .Select(m => new AccessPreviewMessage
                {
                    Id = m.Id,
                    Mailbox = m.Mailbox.Name,
                    ReceivedDate = m.ReceivedDate,
                    From = m.From,
                    DeliveredTo = m.DeliveredTo,
                    Subject = m.Subject,
                    IsUnread = m.IsUnread,
                })
                .ToListAsync(cancellationToken);

            return new AccessPreviewView
            {
                Access = access,
                AccountEnabled = accountEnabled,
                Total = mailboxes.Sum(m => m.Total),
                Unread = mailboxes.Sum(m => m.Unread),
                Mailboxes = mailboxes.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(m => new AccessPreviewMailbox { Name = m.Name, Total = m.Total }).ToList(),
                Recent = recent,
            };
        }

        private sealed record UserInfo(Guid Id, string UserName, int RoleId, string RoleName, bool IsEnabled);

        private Task<UserInfo> LoadUserAsync(Guid userId, CancellationToken cancellationToken) =>
            dbContext.AppUsers.AsNoTracking().Where(u => u.Id == userId)
                .Select(u => new UserInfo(u.Id, u.UserName, u.RoleId, u.Role.Name, u.IsEnabled))
                .SingleOrDefaultAsync(cancellationToken);

        /// <summary>
        /// Reguły jako tekst do audytu: <c>TYP=wartość</c>, z dopiskiem dla reguły albo grupy wyłączonej i operatora AND.
        /// Wartości reguł (adresy, domeny, IP, listenery) nie są sekretami.
        /// </summary>
        private static List<string> DescribeRules(IEnumerable<AccessRuleGroup> groups) =>
            groups.SelectMany(g => g.Rules.Select(r =>
                    $"{r.Type}={r.Value}"
                    + (g.Operator == AccessRuleGroupOperator.And ? " [AND]" : string.Empty)
                    + (!r.IsEnabled || !g.IsEnabled ? " [disabled]" : string.Empty)))
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToList();

        private Task<List<AccessRuleGroup>> LoadGroupsAsync(Guid userId, CancellationToken cancellationToken) =>
            dbContext.AccessRuleGroups.AsNoTracking().Where(g => g.UserId == userId).Include(g => g.Rules)
                .OrderBy(g => g.Id).ToListAsync(cancellationToken);

        private static AccessRulesView ToView(UserInfo user, List<AccessRuleGroup> groups)
        {
            var byParent = groups.ToLookup(g => g.ParentGroupId);

            AccessRuleGroupView Build(AccessRuleGroup group, HashSet<long> path) => new()
            {
                Id = group.Id,
                Operator = OperatorName(group.Operator),
                IsEnabled = group.IsEnabled,
                Rules = group.Rules.OrderBy(r => r.Id).Select(r => new AccessRuleView
                {
                    Id = r.Id,
                    Type = r.Type.ToString(),
                    Value = r.Value,
                    IsEnabled = r.IsEnabled,
                }).ToList(),
                Groups = byParent[group.Id].Where(c => path.Add(c.Id)).Select(c => Build(c, path)).ToList(),
            };

            List<AccessRuleGroupView> roots = byParent[null].Select(g => Build(g, new HashSet<long> { g.Id })).ToList();
            bool simple = groups.Count == 0 ||
                (groups.Count == 1 && roots.Count == 1 && groups[0].IsEnabled && groups[0].Operator == AccessRuleGroupOperator.Or);

            return new AccessRulesView
            {
                UserId = user.Id,
                UserName = user.UserName,
                Role = user.RoleName,
                IsEnabled = user.IsEnabled,
                RulesApply = user.RoleId == Role.UserId,
                IsSimple = simple,
                Version = ComputeVersion(groups),
                Groups = roots,
            };
        }

        /// <summary>
        /// Skrót FNV-1a 64 z kanonicznego opisu drzewa (ID, operatory, flagi, reguły). Zmienia się przy każdej
        /// zmianie reguł, także przy zapisie identycznej treści (nowe ID).
        /// </summary>
        internal static string ComputeVersion(IEnumerable<AccessRuleGroup> groups)
        {
            var text = new StringBuilder();
            foreach (AccessRuleGroup g in groups.OrderBy(g => g.Id))
            {
                text.Append('g').Append(g.Id).Append(':').Append(g.ParentGroupId?.ToString(CultureInfo.InvariantCulture) ?? "-")
                    .Append(':').Append((int)g.Operator).Append(':').Append(g.IsEnabled ? '1' : '0').Append('\n');
                foreach (AccessRule r in g.Rules.OrderBy(r => r.Id))
                {
                    text.Append('r').Append(r.Id).Append(':').Append(r.Type).Append(':').Append(r.IsEnabled ? '1' : '0')
                        .Append(':').Append(r.Value).Append('\n');
                }
            }

            ulong hash = 14695981039346656037UL;
            foreach (byte b in Encoding.UTF8.GetBytes(text.ToString()))
            {
                hash ^= b;
                hash *= 1099511628211UL;
            }

            return hash.ToString("x16", CultureInfo.InvariantCulture);
        }

        private static string OperatorName(AccessRuleGroupOperator op) => op == AccessRuleGroupOperator.And ? "AND" : "OR";

        /// <summary>ADR-055: odwołania <c>$nazwa</c> muszą wskazywać istniejącą grupę o rodzaju pasującym do typu reguły.</summary>
        private async Task<IDictionary<string, string[]>> ValidateReferencesAsync(List<ParsedGroup> groups, CancellationToken cancellationToken)
        {
            var references = new List<ParsedRule>();
            void Visit(ParsedGroup g)
            {
                references.AddRange(g.Rules.Where(r => AclObjects.IsReference(r.Value)));
                g.Groups.ForEach(Visit);
            }

            groups.ForEach(Visit);
            var errors = new Dictionary<string, string[]>();
            if (references.Count == 0)
            {
                return errors;
            }

            var names = references.Select(r => AclObjectGroup.NormalizeName(r.Value.Substring(1))).Distinct().ToList();
            var kinds = await dbContext.AclObjectGroups.AsNoTracking().Where(g => names.Contains(g.NormalizedName))
                .ToDictionaryAsync(g => g.NormalizedName, g => g.Kind, cancellationToken);
            var messages = new List<string>();
            foreach (var r in references)
            {
                if (!kinds.TryGetValue(AclObjectGroup.NormalizeName(r.Value.Substring(1)), out var kind))
                {
                    messages.Add($"Object group '{r.Value.Substring(1)}' does not exist.");
                }
                else if (AclObjects.KindFor(r.Type) != kind)
                {
                    messages.Add($"Object group '{r.Value.Substring(1)}' holds {kind} entries and cannot be used with {r.Type}.");
                }
            }

            if (messages.Count > 0)
            {
                errors["rules"] = messages.Distinct().ToArray();
            }

            return errors;
        }

        private sealed record ParsedRule(AccessRuleType Type, string Value, bool IsEnabled);

        private sealed record ParsedGroup(AccessRuleGroupOperator Operator, bool IsEnabled, List<ParsedRule> Rules, List<ParsedGroup> Groups);

        private sealed class ParseResult
        {
            public List<ParsedGroup> Groups { get; } = new();
            public Dictionary<string, List<string>> ErrorLists { get; } = new();
            public int RuleCount { get; set; }
            public int GroupCount { get; set; }

            public IDictionary<string, string[]> Errors => ErrorLists.ToDictionary(e => e.Key, e => e.Value.ToArray());

            public void Add(string field, string message)
            {
                if (!ErrorLists.TryGetValue(field, out var list))
                {
                    ErrorLists[field] = list = new List<string>();
                }

                list.Add(message);
            }
        }

        private static (List<ParsedGroup> Groups, IDictionary<string, string[]> Errors, int RuleCount, int GroupCount) Parse(AccessRulesInput input)
        {
            var result = new ParseResult();
            if (input == null)
            {
                result.Add("body", "Brak danych reguł.");
            }
            else if (input.Rules != null && input.Groups != null)
            {
                result.Add("rules", "Podaj albo 'rules' (jedna grupa OR), albo 'groups', nie oba naraz.");
            }
            else if (input.Rules != null)
            {
                // Model v1 (ADR-006): lista reguł = jedna grupa główna OR. Pusta lista = brak reguł (brak grup).
                var rules = ParseRules(input.Rules, "rules", result);
                if (input.Rules.Count > 0)
                {
                    result.GroupCount = 1;
                    result.Groups.Add(new ParsedGroup(AccessRuleGroupOperator.Or, true, rules, new List<ParsedGroup>()));
                }
            }
            else
            {
                List<AccessRuleGroupInput> groups = input.Groups ?? new List<AccessRuleGroupInput>();
                for (int i = 0; i < groups.Count; i++)
                {
                    ParsedGroup group = ParseGroup(groups[i], $"groups[{i}]", 1, result);
                    if (group != null)
                    {
                        result.Groups.Add(group);
                    }
                }
            }

            if (result.RuleCount > MaxRules)
            {
                result.Add("rules", $"Użytkownik może mieć najwyżej {MaxRules} reguł.");
            }

            if (result.GroupCount > MaxGroups)
            {
                result.Add("groups", $"Użytkownik może mieć najwyżej {MaxGroups} grup.");
            }

            return (result.Groups, result.Errors, result.RuleCount, result.GroupCount);
        }

        private static ParsedGroup ParseGroup(AccessRuleGroupInput input, string path, int depth, ParseResult result)
        {
            result.GroupCount++;
            if (input == null)
            {
                result.Add(path, "Grupa nie może być pusta (null).");
                return null;
            }

            if (depth > MaxDepth)
            {
                result.Add(path, $"Grupy można zagnieżdżać najwyżej na {MaxDepth} poziomy.");
                return null;
            }

            AccessRuleGroupOperator op = AccessRuleGroupOperator.Or;
            string opText = input.Operator?.Trim();
            if (string.Equals(opText, "AND", StringComparison.OrdinalIgnoreCase))
            {
                op = AccessRuleGroupOperator.And;
            }
            else if (!string.IsNullOrEmpty(opText) && !string.Equals(opText, "OR", StringComparison.OrdinalIgnoreCase))
            {
                result.Add($"{path}.operator", "Operator musi mieć wartość OR albo AND.");
            }

            var rules = ParseRules(input.Rules ?? new List<AccessRuleInput>(), $"{path}.rules", result);
            var children = new List<ParsedGroup>();
            List<AccessRuleGroupInput> childInputs = input.Groups ?? new List<AccessRuleGroupInput>();
            for (int i = 0; i < childInputs.Count; i++)
            {
                ParsedGroup child = ParseGroup(childInputs[i], $"{path}.groups[{i}]", depth + 1, result);
                if (child != null)
                {
                    children.Add(child);
                }
            }

            return new ParsedGroup(op, input.IsEnabled ?? true, rules, children);
        }

        private static List<ParsedRule> ParseRules(List<AccessRuleInput> inputs, string path, ParseResult result)
        {
            var rules = new List<ParsedRule>();
            var seen = new HashSet<(AccessRuleType, string)>();
            for (int i = 0; i < inputs.Count; i++)
            {
                result.RuleCount++;
                string rulePath = $"{path}[{i}]";
                AccessRuleInput input = inputs[i];
                if (input == null)
                {
                    result.Add(rulePath, "Reguła nie może być pusta (null).");
                    continue;
                }

                if (!TryParseType(input.Type, out AccessRuleType type))
                {
                    result.Add($"{rulePath}.type", $"Nieznany typ reguły. Dozwolone: {string.Join(", ", RuleTypeNames)}.");
                    continue;
                }

                if (input.Value != null && input.Value.Length > MaxValueLength)
                {
                    result.Add($"{rulePath}.value", $"Wartość może mieć najwyżej {MaxValueLength} znaków.");
                    continue;
                }

                if (!AccessRuleValueNormalizer.TryNormalize(type, input.Value, out string normalized, out string error))
                {
                    result.Add($"{rulePath}.value", error);
                    continue;
                }

                if (!seen.Add((type, normalized)))
                {
                    result.Add($"{rulePath}.value", "Ta sama reguła występuje w grupie więcej niż raz.");
                    continue;
                }

                rules.Add(new ParsedRule(type, normalized, input.IsEnabled ?? true));
            }

            return rules;
        }

        /// <summary>Nazwa typu bez rozróżniania wielkości liter; liczby (np. <c>1</c>) nie są akceptowane.</summary>
        public static bool TryParseType(string text, out AccessRuleType type)
        {
            type = default;
            string trimmed = text?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return false;
            }

            string name = RuleTypeNames.FirstOrDefault(n => string.Equals(n, trimmed, StringComparison.OrdinalIgnoreCase));
            return name != null && Enum.TryParse(name, out type);
        }

        private static AccessRuleGroup ToEntity(ParsedGroup group, Guid? userId, long? userGroupId, AccessRuleGroup parent, DateTime now)
        {
            var entity = new AccessRuleGroup
            {
                UserId = userId,
                UserGroupId = userGroupId,
                Operator = group.Operator,
                IsEnabled = group.IsEnabled,
                ParentGroup = parent,
                CreatedAt = now,
            };
            foreach (ParsedRule rule in group.Rules)
            {
                entity.Rules.Add(new AccessRule { Type = rule.Type, Value = rule.Value, IsEnabled = rule.IsEnabled, CreatedAt = now });
            }

            foreach (ParsedGroup child in group.Groups)
            {
                entity.ChildGroups.Add(ToEntity(child, userId, userGroupId, entity, now));
            }

            return entity;
        }

        /// <summary>Migawka jak w <see cref="MessageAccessService.GetPrincipalAsync(Guid, CancellationToken)"/>: tylko włączone reguły i grupy.</summary>
        private static AccessRuleGroupSnapshot ToSnapshot(ParsedGroup group) => new(
            group.Operator,
            group.Rules.Where(r => r.IsEnabled).Select(r => new AccessRuleSnapshot(r.Type, r.Value)).ToList(),
            group.Groups.Where(g => g.IsEnabled).Select(ToSnapshot).ToList());

        private static AccessRulesResult Invalid(IDictionary<string, string[]> errors) =>
            new() { Outcome = AccessRulesOutcome.Invalid, Errors = errors };
    }
}
