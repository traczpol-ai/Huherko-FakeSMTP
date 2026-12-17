using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Mail;

namespace Huherko.FakeSmtp.Server.MailRules
{
    public sealed class MailRuleInput
    {
        public string Name { get; set; }
        public int? Priority { get; set; }
        public bool IsEnabled { get; set; } = true;
        public bool StopProcessing { get; set; }
        public bool MatchAll { get; set; } = true;
        public List<MailRuleCondition> Conditions { get; set; } = new List<MailRuleCondition>();
        public List<MailRuleAction> Actions { get; set; } = new List<MailRuleAction>();
    }

    public sealed class MailRuleView
    {
        public Guid Id { get; init; }
        public string Name { get; init; }
        public int Priority { get; init; }
        public bool IsEnabled { get; init; }
        public bool StopProcessing { get; init; }
        public bool MatchAll { get; init; }
        public IReadOnlyList<MailRuleCondition> Conditions { get; init; }
        public IReadOnlyList<MailRuleAction> Actions { get; init; }

        /// <summary>Akcje wskazujące folder, którego już nie ma, są pomijane; tu ich opis.</summary>
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    }

    public enum MailRuleOutcome
    {
        Succeeded,
        Invalid,
        NotFound,
        Conflict,
    }

    public sealed class MailRuleResult
    {
        public MailRuleOutcome Outcome { get; init; }
        public string[] Errors { get; init; } = Array.Empty<string>();
        public MailRuleView Rule { get; init; }
        public bool Succeeded => Outcome == MailRuleOutcome.Succeeded;
    }

    public sealed class MailRuleSample
    {
        public Guid Id { get; init; }
        public string From { get; init; }
        public string Subject { get; init; }
        public DateTime ReceivedDate { get; init; }
    }

    public sealed class MailRuleTestResult
    {
        public MailRuleOutcome Outcome { get; init; }
        public string[] Errors { get; init; } = Array.Empty<string>();

        /// <summary>Ile ostatnich wiadomości z zakresu użytkownika sprawdzono.</summary>
        public int Scanned { get; init; }
        public int Matched { get; init; }
        public IReadOnlyList<MailRuleSample> Samples { get; init; } = Array.Empty<MailRuleSample>();
    }

    public sealed class MailRuleRunResult
    {
        public MailRuleOutcome Outcome { get; init; }
        public string[] Errors { get; init; } = Array.Empty<string>();
        public int Scanned { get; init; }
        public int Matched { get; init; }
    }

    /// <summary>Podpowiedź do tworzenia reguły z wiadomości (menu kontekstowe): wartości do wyboru przez użytkownika.</summary>
    public sealed class MailRuleDraft
    {
        public Guid MessageId { get; init; }
        public string Name { get; init; }
        public string SenderAddress { get; init; }
        public string SenderDomain { get; init; }
        public string Subject { get; init; }
        public IReadOnlyList<string> Recipients { get; init; } = Array.Empty<string>();
    }

    /// <summary>
    /// ADR-060: reguły poczty per użytkownik. Reguły działają wyłącznie na widok ich właściciela (foldery, stan, kategorie,
    /// indywidualne usunięcie) przez te same usługi co ręczne operacje, więc nie wychodzą poza zakres ACL użytkownika.
    /// </summary>
    public interface IUserMailRuleService
    {
        Task<IReadOnlyList<MailRuleView>> ListAsync(Guid userId, CancellationToken cancellationToken = default);
        Task<MailRuleResult> CreateAsync(Guid userId, MailRuleInput input, CancellationToken cancellationToken = default);
        Task<MailRuleResult> UpdateAsync(Guid userId, Guid id, MailRuleInput input, CancellationToken cancellationToken = default);
        Task<MailRuleResult> DeleteAsync(Guid userId, Guid id, CancellationToken cancellationToken = default);

        /// <summary>Próba na sucho: które z ostatnich wiadomości użytkownika pasują do (jeszcze niezapisanej) reguły.</summary>
        Task<MailRuleTestResult> TestAsync(Guid userId, MailRuleInput input, CancellationToken cancellationToken = default);

        /// <summary>Wykonuje zapisaną regułę na ostatnich wiadomościach z zakresu użytkownika.</summary>
        Task<MailRuleRunResult> RunAsync(Guid userId, Guid id, CancellationToken cancellationToken = default);

        Task<MailRuleDraft> DraftFromMessageAsync(Guid userId, Guid messageId, CancellationToken cancellationToken = default);

        /// <summary>Stosuje reguły wszystkich użytkowników, którzy widzą nową wiadomość. Zwraca liczbę wykonanych akcji.</summary>
        Task<int> ApplyToNewMessageAsync(Guid messageId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc />
    public sealed class UserMailRuleService : IUserMailRuleService
    {
        public const int MaxRulesPerUser = 100;
        public const int MaxItems = 10;
        public const int MaxValueLength = 500;
        public const int ScanLimit = 2000;
        public const int SampleLimit = 20;

        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        private readonly FakeSmtpDbContext dbContext;
        private readonly IMessageAccessService accessService;
        private readonly IUserFolderService folders;
        private readonly IAuditLog audit;
        private readonly ILogger<UserMailRuleService> logger;

        public UserMailRuleService(FakeSmtpDbContext dbContext, IMessageAccessService accessService, IUserFolderService folders,
            IAuditLog audit = null, ILogger<UserMailRuleService> logger = null)
        {
            this.dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
            this.accessService = accessService ?? throw new ArgumentNullException(nameof(accessService));
            this.folders = folders ?? throw new ArgumentNullException(nameof(folders));
            this.audit = audit ?? NullAuditLog.Instance;
            this.logger = logger;
        }

        public async Task<IReadOnlyList<MailRuleView>> ListAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            var rows = await dbContext.UserMailRules.AsNoTracking().Where(r => r.UserId == userId)
                .OrderBy(r => r.Priority).ThenBy(r => r.CreatedAt).ToListAsync(cancellationToken);
            var paths = (await folders.ListAsync(userId, cancellationToken)).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return rows.Select(r => ToView(r, paths)).ToList();
        }

        public async Task<MailRuleResult> CreateAsync(Guid userId, MailRuleInput input, CancellationToken cancellationToken = default)
        {
            string[] errors = await ValidateAsync(userId, input, cancellationToken);
            if (errors.Length > 0)
            {
                return new MailRuleResult { Outcome = MailRuleOutcome.Invalid, Errors = errors };
            }

            if (await dbContext.UserMailRules.CountAsync(r => r.UserId == userId, cancellationToken) >= MaxRulesPerUser)
            {
                return new MailRuleResult { Outcome = MailRuleOutcome.Conflict, Errors = new[] { $"At most {MaxRulesPerUser} rules per user." } };
            }

            int priority = input.Priority ?? (await dbContext.UserMailRules.Where(r => r.UserId == userId).Select(r => (int?)r.Priority).MaxAsync(cancellationToken) ?? -1) + 1;
            var rule = new UserMailRule { Id = Guid.NewGuid(), UserId = userId, Priority = priority };
            Apply(rule, input);
            dbContext.UserMailRules.Add(rule);
            await dbContext.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync(new AuditEntry(AuditActions.MailRuleCreated).Target(AuditTargets.MailRule, rule.Id, rule.Name), cancellationToken);
            return await ResultAsync(rule, cancellationToken);
        }

        public async Task<MailRuleResult> UpdateAsync(Guid userId, Guid id, MailRuleInput input, CancellationToken cancellationToken = default)
        {
            UserMailRule rule = await dbContext.UserMailRules.SingleOrDefaultAsync(r => r.Id == id && r.UserId == userId, cancellationToken);
            if (rule == null)
            {
                return new MailRuleResult { Outcome = MailRuleOutcome.NotFound, Errors = new[] { "Rule not found." } };
            }

            string[] errors = await ValidateAsync(userId, input, cancellationToken);
            if (errors.Length > 0)
            {
                return new MailRuleResult { Outcome = MailRuleOutcome.Invalid, Errors = errors };
            }

            if (input.Priority.HasValue)
            {
                rule.Priority = input.Priority.Value;
            }

            Apply(rule, input);
            await dbContext.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync(new AuditEntry(AuditActions.MailRuleUpdated).Target(AuditTargets.MailRule, rule.Id, rule.Name), cancellationToken);
            return await ResultAsync(rule, cancellationToken);
        }

        public async Task<MailRuleResult> DeleteAsync(Guid userId, Guid id, CancellationToken cancellationToken = default)
        {
            UserMailRule rule = await dbContext.UserMailRules.SingleOrDefaultAsync(r => r.Id == id && r.UserId == userId, cancellationToken);
            if (rule == null)
            {
                return new MailRuleResult { Outcome = MailRuleOutcome.NotFound, Errors = new[] { "Rule not found." } };
            }

            dbContext.UserMailRules.Remove(rule);
            await dbContext.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync(new AuditEntry(AuditActions.MailRuleDeleted).Target(AuditTargets.MailRule, rule.Id, rule.Name), cancellationToken);
            return new MailRuleResult { Outcome = MailRuleOutcome.Succeeded };
        }

        public async Task<MailRuleTestResult> TestAsync(Guid userId, MailRuleInput input, CancellationToken cancellationToken = default)
        {
            string[] errors = await ValidateAsync(userId, input, cancellationToken, requireName: false);
            if (errors.Length > 0)
            {
                return new MailRuleTestResult { Outcome = MailRuleOutcome.Invalid, Errors = errors };
            }

            AccessPrincipal principal = await accessService.GetPrincipalAsync(userId, cancellationToken);
            var candidates = await LoadCandidatesAsync(principal, cancellationToken);
            var matched = candidates.Where(c => MailRuleMatcher.Matches(input.Conditions, input.MatchAll, c.Facts)).ToList();
            return new MailRuleTestResult
            {
                Outcome = MailRuleOutcome.Succeeded,
                Scanned = candidates.Count,
                Matched = matched.Count,
                Samples = matched.Take(SampleLimit).Select(c => c.Sample).ToList(),
            };
        }

        public async Task<MailRuleRunResult> RunAsync(Guid userId, Guid id, CancellationToken cancellationToken = default)
        {
            UserMailRule rule = await dbContext.UserMailRules.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id && r.UserId == userId, cancellationToken);
            if (rule == null)
            {
                return new MailRuleRunResult { Outcome = MailRuleOutcome.NotFound, Errors = new[] { "Rule not found." } };
            }

            AccessPrincipal principal = await accessService.GetPrincipalAsync(userId, cancellationToken);
            bool canMarkRead = await CanMarkReadAsync(userId, principal, cancellationToken);
            var conditions = ReadConditions(rule);
            var actions = ReadActions(rule);
            var candidates = await LoadCandidatesAsync(principal, cancellationToken);
            var matched = candidates.Where(c => MailRuleMatcher.Matches(conditions, rule.MatchAll, c.Facts)).ToList();
            foreach (var candidate in matched)
            {
                await ExecuteAsync(userId, principal, canMarkRead, candidate.Sample.Id, actions, cancellationToken);
            }

            await audit.RecordAsync(new AuditEntry(AuditActions.MailRuleRun).Target(AuditTargets.MailRule, rule.Id, rule.Name)
                .With("scanned", candidates.Count).With("matched", matched.Count), cancellationToken);
            return new MailRuleRunResult { Outcome = MailRuleOutcome.Succeeded, Scanned = candidates.Count, Matched = matched.Count };
        }

        public async Task<MailRuleDraft> DraftFromMessageAsync(Guid userId, Guid messageId, CancellationToken cancellationToken = default)
        {
            AccessPrincipal principal = await accessService.GetPrincipalAsync(userId, cancellationToken);
            var row = await accessService.ApplyScope(dbContext.Messages.AsNoTracking(), principal).Where(m => m.Id == messageId)
                .Select(m => new { m.From, m.To, m.HeaderRecipients, m.Subject }).FirstOrDefaultAsync(cancellationToken);
            if (row == null)
            {
                return null;
            }

            var facts = MailRuleFacts.From(row.From, row.To, row.HeaderRecipients, row.Subject, null, principal);
            return new MailRuleDraft
            {
                MessageId = messageId,
                Name = string.IsNullOrWhiteSpace(row.Subject) ? "New rule" : Truncate("Rule: " + row.Subject.Trim(), 100),
                SenderAddress = facts.SenderAddress,
                SenderDomain = facts.SenderDomain,
                Subject = (row.Subject ?? string.Empty).Trim(),
                Recipients = facts.Recipients,
            };
        }

        public async Task<int> ApplyToNewMessageAsync(Guid messageId, CancellationToken cancellationToken = default)
        {
            List<Guid> owners = await dbContext.UserMailRules.AsNoTracking().Where(r => r.IsEnabled).Select(r => r.UserId).Distinct().ToListAsync(cancellationToken);
            if (owners.Count == 0)
            {
                return 0;
            }

            var raw = await dbContext.Messages.AsNoTracking().Where(m => m.Id == messageId)
                .Select(m => new { m.From, m.To, m.HeaderRecipients, m.Subject, m.BodyText }).FirstOrDefaultAsync(cancellationToken);
            if (raw == null)
            {
                return 0;
            }

                        int executed = 0;
            foreach (Guid userId in owners)
            {
                try
                {
                    AccessPrincipal principal = await accessService.GetPrincipalAsync(userId, cancellationToken);
                    if (principal.UserId == null || !await accessService.ApplyScope(dbContext.Messages.AsNoTracking(), principal).AnyAsync(m => m.Id == messageId, cancellationToken))
                    {
                        continue;
                    }

                    MailRuleFacts facts = MailRuleFacts.From(raw.From, raw.To, raw.HeaderRecipients, raw.Subject, raw.BodyText, principal);
                    bool canMarkRead = await CanMarkReadAsync(userId, principal, cancellationToken);
                    var rules = await dbContext.UserMailRules.AsNoTracking().Where(r => r.UserId == userId && r.IsEnabled)
                        .OrderBy(r => r.Priority).ThenBy(r => r.CreatedAt).ToListAsync(cancellationToken);
                    foreach (UserMailRule rule in rules)
                    {
                        if (!MailRuleMatcher.Matches(ReadConditions(rule), rule.MatchAll, facts))
                        {
                            continue;
                        }

                        executed += await ExecuteAsync(userId, principal, canMarkRead, messageId, ReadActions(rule), cancellationToken);
                        if (rule.StopProcessing)
                        {
                            break;
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Reguły jednego użytkownika nie mogą zablokować przyjęcia poczty ani reguł pozostałych.
                    logger?.LogWarning(ex, "Mail rules of user {UserId} failed for message {MessageId}", userId, messageId);
                }
            }

            return executed;
        }

        private async Task<bool> CanMarkReadAsync(Guid userId, AccessPrincipal principal, CancellationToken cancellationToken)
        {
            AppUser user = await dbContext.AppUsers.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
            if (user == null)
            {
                return false;
            }

            user.GroupGrants = await UserGroupPermissions.LoadAsync(dbContext, userId, cancellationToken);
            return principal.IsAdministrator || user.EffectiveCanMarkMessagesRead;
        }

        private sealed class Candidate
        {
            public MailRuleFacts Facts { get; init; }
            public MailRuleSample Sample { get; init; }
        }

        private async Task<List<Candidate>> LoadCandidatesAsync(AccessPrincipal principal, CancellationToken cancellationToken)
        {
            var rows = await accessService.ApplyScope(dbContext.Messages.AsNoTracking(), principal)
                .OrderByDescending(m => m.ReceivedDate).Take(ScanLimit)
                .Select(m => new { m.Id, m.From, m.To, m.HeaderRecipients, m.Subject, m.BodyText, m.ReceivedDate })
                .ToListAsync(cancellationToken);
            return rows.Select(r => new Candidate
            {
                Facts = MailRuleFacts.From(r.From, r.To, r.HeaderRecipients, r.Subject, r.BodyText, principal),
                Sample = new MailRuleSample { Id = r.Id, From = r.From, Subject = r.Subject, ReceivedDate = r.ReceivedDate },
            }).ToList();
        }

        /// <summary>Wykonuje akcje na wiadomości w widoku użytkownika; zwraca liczbę wykonanych.</summary>
        private async Task<int> ExecuteAsync(Guid userId, AccessPrincipal principal, bool canMarkRead, Guid messageId,
            IReadOnlyList<MailRuleAction> actions, CancellationToken cancellationToken)
        {
            int executed = 0;
            var ids = new[] { messageId };
            foreach (MailRuleAction action in actions)
            {
                if (!Enum.TryParse(action.Type, true, out MailRuleActionType type))
                {
                    continue;
                }

                switch (type)
                {
                    case MailRuleActionType.MoveToFolder:
                    case MailRuleActionType.CopyToFolder:
                        UserFolder folder = await folders.ResolveAsync(userId, action.Folder, cancellationToken);
                        if (folder != null)
                        {
                            var (outcome, _) = await folders.MoveAsync(principal, ids, folder.Id, type == MailRuleActionType.CopyToFolder, cancellationToken);
                            executed += outcome == MailFolderOutcome.Succeeded ? 1 : 0;
                        }

                        break;
                    case MailRuleActionType.MarkRead:
                        if (canMarkRead)
                        {
                            await SetReadAsync(userId, messageId, cancellationToken);
                            executed++;
                        }

                        break;
                    case MailRuleActionType.MarkImportant:
                        executed += (await folders.SetImportantAsync(principal, ids, true, cancellationToken)).Updated.Count;
                        break;
                    case MailRuleActionType.SetCategory:
                        await AddCategoryAsync(userId, messageId, action.Category, cancellationToken);
                        executed++;
                        break;
                    case MailRuleActionType.DeleteFromMyMailbox:
                        if (!await IsInDeletedItemsAsync(userId, messageId, cancellationToken))
                        {
                            executed += (await folders.TrashAsync(principal, ids, cancellationToken)).Updated.Count;
                        }

                        break;
                }
            }

            return executed;
        }

        private Task<bool> IsInDeletedItemsAsync(Guid userId, Guid messageId, CancellationToken cancellationToken) =>
            dbContext.UserMessageFolders.AsNoTracking()
                .AnyAsync(l => l.UserId == userId && l.MessageId == messageId && l.Folder.Kind == UserFolderKind.Deleted, cancellationToken);

        private async Task SetReadAsync(Guid userId, Guid messageId, CancellationToken cancellationToken)
        {
            await UserFolderResolver.WriteLock.WaitAsync(cancellationToken);
            try
            {
                UserMessageState state = await dbContext.UserMessageStates.SingleOrDefaultAsync(s => s.UserId == userId && s.MessageId == messageId, cancellationToken);
                if (state == null)
                {
                    dbContext.UserMessageStates.Add(new UserMessageState { UserId = userId, MessageId = messageId, IsRead = true });
                }
                else
                {
                    state.IsRead = true;
                    state.UpdatedAt = DateTime.UtcNow;
                }

                await dbContext.SaveChangesAsync(cancellationToken);
            }
            finally
            {
                UserFolderResolver.WriteLock.Release();
            }
        }

        private async Task AddCategoryAsync(Guid userId, Guid messageId, string category, CancellationToken cancellationToken)
        {
            await UserFolderResolver.WriteLock.WaitAsync(cancellationToken);
            try
            {
                UserMessageState state = await dbContext.UserMessageStates.SingleOrDefaultAsync(s => s.UserId == userId && s.MessageId == messageId, cancellationToken);
                if (state == null)
                {
                    state = new UserMessageState { UserId = userId, MessageId = messageId };
                    dbContext.UserMessageStates.Add(state);
                }

                var existing = (state.Categories ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(c => c.Trim()).ToList();
                if (!existing.Contains(category, StringComparer.OrdinalIgnoreCase))
                {
                    existing.Add(category);
                    string joined = string.Join(",", existing);
                    if (joined.Length <= UserMailStateModelConfiguration.CategoriesMaxLength)
                    {
                        state.Categories = joined;
                        state.UpdatedAt = DateTime.UtcNow;
                    }
                }

                await dbContext.SaveChangesAsync(cancellationToken);
            }
            finally
            {
                UserFolderResolver.WriteLock.Release();
            }
        }

        private async Task<string[]> ValidateAsync(Guid userId, MailRuleInput input, CancellationToken cancellationToken, bool requireName = true)
        {
            var errors = new List<string>();
            if (input == null)
            {
                return new[] { "Rule is required." };
            }

            string name = input.Name?.Trim();
            if (requireName && string.IsNullOrEmpty(name))
            {
                errors.Add("Rule name is required.");
            }
            else if (name != null && name.Length > 100)
            {
                errors.Add("Rule name is too long (max 100 characters).");
            }

            if (input.Priority is < 0)
            {
                errors.Add("Priority cannot be negative.");
            }

            if (input.Conditions == null || input.Conditions.Count == 0)
            {
                errors.Add("At least one condition is required.");
            }
            else if (input.Conditions.Count > MaxItems)
            {
                errors.Add($"At most {MaxItems} conditions.");
            }
            else
            {
                foreach (MailRuleCondition c in input.Conditions)
                {
                    if (!MailRuleMatcher.TryParse(c, out _, out _))
                    {
                        errors.Add($"Unknown condition field or operator: '{c?.Field}' '{c?.Operator}'.");
                    }
                    else if (string.IsNullOrWhiteSpace(c.Value) || c.Value.Length > MaxValueLength)
                    {
                        errors.Add($"Condition value must be 1-{MaxValueLength} characters.");
                    }
                }
            }

            if (input.Actions == null || input.Actions.Count == 0)
            {
                errors.Add("At least one action is required.");
            }
            else if (input.Actions.Count > MaxItems)
            {
                errors.Add($"At most {MaxItems} actions.");
            }
            else
            {
                AccessPrincipal principal = null;
                bool? canMarkRead = null;
                foreach (MailRuleAction a in input.Actions)
                {
                    if (a == null || !Enum.TryParse(a.Type, true, out MailRuleActionType type) || !Enum.IsDefined(type))
                    {
                        errors.Add($"Unknown action type: '{a?.Type}'.");
                        continue;
                    }

                    if (type is MailRuleActionType.MoveToFolder or MailRuleActionType.CopyToFolder)
                    {
                        if (string.IsNullOrWhiteSpace(a.Folder) || await folders.ResolveAsync(userId, a.Folder.Trim(), cancellationToken) == null)
                        {
                            errors.Add($"Folder '{a.Folder}' does not exist.");
                        }
                    }
                    else if (type == MailRuleActionType.SetCategory)
                    {
                        string category = a.Category?.Trim();
                        if (string.IsNullOrEmpty(category) || category.Length > 50 || category.Contains(','))
                        {
                            errors.Add("Category must be 1-50 characters without commas.");
                        }
                    }
                    else if (type == MailRuleActionType.MarkRead)
                    {
                        principal ??= await accessService.GetPrincipalAsync(userId, cancellationToken);
                        canMarkRead ??= await CanMarkReadAsync(userId, principal, cancellationToken);
                        if (canMarkRead != true)
                        {
                            errors.Add("You do not have permission to mark messages as read.");
                        }
                    }
                }

                int final = input.Actions.Count(a => a != null && string.Equals(a.Type, nameof(MailRuleActionType.DeleteFromMyMailbox), StringComparison.OrdinalIgnoreCase));
                if (final > 0 && input.Actions.Any(a => a != null && string.Equals(a.Type, nameof(MailRuleActionType.MoveToFolder), StringComparison.OrdinalIgnoreCase)))
                {
                    errors.Add("Move to folder and delete cannot be combined in one rule.");
                }
            }

            return errors.ToArray();
        }

        private static void Apply(UserMailRule rule, MailRuleInput input)
        {
            rule.Name = input.Name?.Trim() ?? rule.Name ?? string.Empty;
            rule.IsEnabled = input.IsEnabled;
            rule.StopProcessing = input.StopProcessing;
            rule.MatchAll = input.MatchAll;
            rule.ConditionsJson = JsonSerializer.Serialize(input.Conditions.Select(c => new MailRuleCondition
            {
                Field = Enum.Parse<MailRuleField>(c.Field, true).ToString(),
                Operator = Enum.Parse<MailRuleOperator>(c.Operator, true).ToString(),
                Value = c.Value.Trim(),
            }), Json);
            rule.ActionsJson = JsonSerializer.Serialize(input.Actions.Select(a => new MailRuleAction
            {
                Type = Enum.Parse<MailRuleActionType>(a.Type, true).ToString(),
                Folder = a.Folder?.Trim(),
                Category = a.Category?.Trim(),
            }), Json);
            rule.UpdatedAt = DateTime.UtcNow;
        }

        private async Task<MailRuleResult> ResultAsync(UserMailRule rule, CancellationToken cancellationToken)
        {
            var paths = (await folders.ListAsync(rule.UserId, cancellationToken)).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return new MailRuleResult { Outcome = MailRuleOutcome.Succeeded, Rule = ToView(rule, paths) };
        }

        private static List<MailRuleCondition> ReadConditions(UserMailRule rule) =>
            JsonSerializer.Deserialize<List<MailRuleCondition>>(rule.ConditionsJson, Json) ?? new List<MailRuleCondition>();

        private static List<MailRuleAction> ReadActions(UserMailRule rule) =>
            JsonSerializer.Deserialize<List<MailRuleAction>>(rule.ActionsJson, Json) ?? new List<MailRuleAction>();

        private static MailRuleView ToView(UserMailRule rule, ISet<string> folderPaths)
        {
            var actions = ReadActions(rule);
            var warnings = actions
                .Where(a => !string.IsNullOrEmpty(a.Folder) && !folderPaths.Contains(a.Folder))
                .Select(a => $"Folder '{a.Folder}' no longer exists; the action is skipped.").ToList();
            return new MailRuleView
            {
                Id = rule.Id,
                Name = rule.Name,
                Priority = rule.Priority,
                IsEnabled = rule.IsEnabled,
                StopProcessing = rule.StopProcessing,
                MatchAll = rule.MatchAll,
                Conditions = ReadConditions(rule),
                Actions = actions,
                Warnings = warnings,
            };
        }

        private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];
    }
}
