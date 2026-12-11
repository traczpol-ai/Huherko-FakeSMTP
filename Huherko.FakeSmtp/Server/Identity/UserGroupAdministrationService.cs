using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;
using Microsoft.EntityFrameworkCore;

namespace Huherko.FakeSmtp.Server.Identity
{
    public enum UserGroupOutcome { Succeeded, NotFound, Invalid, DuplicateName }

    public sealed class UserGroupResult
    {
        public UserGroupOutcome Outcome { get; init; }
        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
        public UserGroupView Group { get; init; }
        public bool Succeeded => Outcome == UserGroupOutcome.Succeeded;
    }

    public sealed class UserGroupMemberView
    {
        public Guid UserId { get; init; }
        public string UserName { get; init; }
        public string DisplayName { get; init; }
    }

    public sealed class UserGroupView
    {
        public long Id { get; init; }
        public string Name { get; init; }
        public string Description { get; init; }
        public bool IsEnabled { get; init; }
        public bool CanMarkMessagesRead { get; init; }
        public bool CanDeleteMessages { get; init; }
        public bool CanViewAllRecipients { get; init; }
        public DateTime CreatedAt { get; init; }
        public DateTime? UpdatedAt { get; init; }
        public IReadOnlyList<UserGroupMemberView> Members { get; init; } = Array.Empty<UserGroupMemberView>();
    }

    public sealed class UserGroupCommand
    {
        public string Name { get; init; }
        public string Description { get; init; }
        public bool? IsEnabled { get; init; }
        public bool? CanMarkMessagesRead { get; init; }
        public bool? CanDeleteMessages { get; init; }
        public bool? CanViewAllRecipients { get; init; }
        /// <summary>Gdy podane, zastępuje całą listę członków.</summary>
        public IReadOnlyList<Guid> MemberIds { get; init; }
    }

    public interface IUserGroupAdministrationService
    {
        Task<IReadOnlyList<UserGroupView>> ListAsync(CancellationToken cancellationToken = default);
        Task<UserGroupView> GetAsync(long id, CancellationToken cancellationToken = default);
        Task<UserGroupResult> CreateAsync(Guid actorId, UserGroupCommand command, CancellationToken cancellationToken = default);
        Task<UserGroupResult> UpdateAsync(Guid actorId, long id, UserGroupCommand command, CancellationToken cancellationToken = default);
        Task<UserGroupResult> DeleteAsync(Guid actorId, long id, CancellationToken cancellationToken = default);
    }

    /// <summary>ADR-053: administracja grupami użytkowników. Walidacja i audyt po stronie serwera.</summary>
    public sealed class UserGroupAdministrationService : IUserGroupAdministrationService
    {
        public const int NameMaxLength = 100;
        public const int DescriptionMaxLength = 500;

        private readonly FakeSmtpDbContext dbContext;
        private readonly TimeProvider timeProvider;
        private readonly IAuditLog audit;

        public UserGroupAdministrationService(FakeSmtpDbContext dbContext, TimeProvider timeProvider = null, IAuditLog audit = null)
        {
            this.dbContext = dbContext;
            this.timeProvider = timeProvider ?? TimeProvider.System;
            this.audit = audit ?? NullAuditLog.Instance;
        }

        public async Task<IReadOnlyList<UserGroupView>> ListAsync(CancellationToken cancellationToken = default)
        {
            var groups = await dbContext.UserGroups.AsNoTracking()
                .Include(g => g.Members).ThenInclude(m => m.User)
                .OrderBy(g => g.NormalizedName).ToListAsync(cancellationToken);
            return groups.Select(ToView).ToList();
        }

        public async Task<UserGroupView> GetAsync(long id, CancellationToken cancellationToken = default)
        {
            var group = await dbContext.UserGroups.AsNoTracking()
                .Include(g => g.Members).ThenInclude(m => m.User)
                .SingleOrDefaultAsync(g => g.Id == id, cancellationToken);
            return group == null ? null : ToView(group);
        }

        public async Task<UserGroupResult> CreateAsync(Guid actorId, UserGroupCommand command, CancellationToken cancellationToken = default)
        {
            var errors = Validate(command, requireName: true);
            if (errors.Count > 0) return Fail(UserGroupOutcome.Invalid, errors);

            string normalized = UserGroup.NormalizeName(command.Name);
            if (await dbContext.UserGroups.AnyAsync(g => g.NormalizedName == normalized, cancellationToken))
                return Fail(UserGroupOutcome.DuplicateName, "A group with this name already exists.");

            var memberCheck = await ResolveMembersAsync(command.MemberIds, cancellationToken);
            if (memberCheck.Error != null) return Fail(UserGroupOutcome.Invalid, memberCheck.Error);

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var group = new UserGroup
            {
                Name = command.Name.Trim(),
                NormalizedName = normalized,
                Description = string.IsNullOrWhiteSpace(command.Description) ? null : command.Description.Trim(),
                IsEnabled = command.IsEnabled ?? true,
                CanMarkMessagesRead = command.CanMarkMessagesRead ?? false,
                CanDeleteMessages = command.CanDeleteMessages ?? false,
                CanViewAllRecipients = command.CanViewAllRecipients ?? false,
                CreatedAt = now,
            };
            foreach (var userId in memberCheck.Ids) group.Members.Add(new UserGroupMember { UserId = userId, AddedAt = now });
            dbContext.UserGroups.Add(group);
            await dbContext.SaveChangesAsync(cancellationToken);

            await audit.RecordAsync(Entry(AuditActions.UserGroupCreated, actorId, group)
                .With("memberCount", group.Members.Count).With("isEnabled", group.IsEnabled)
                .With("canMarkMessagesRead", group.CanMarkMessagesRead).With("canDeleteMessages", group.CanDeleteMessages)
                .With("canViewAllRecipients", group.CanViewAllRecipients));
            return new UserGroupResult { Outcome = UserGroupOutcome.Succeeded, Group = await GetAsync(group.Id, cancellationToken) };
        }

        public async Task<UserGroupResult> UpdateAsync(Guid actorId, long id, UserGroupCommand command, CancellationToken cancellationToken = default)
        {
            if (command == null) return Fail(UserGroupOutcome.Invalid, "Request body is required.");
            var errors = Validate(command, requireName: false);
            if (errors.Count > 0) return Fail(UserGroupOutcome.Invalid, errors);

            var group = await dbContext.UserGroups.Include(g => g.Members).SingleOrDefaultAsync(g => g.Id == id, cancellationToken);
            if (group == null) return new UserGroupResult { Outcome = UserGroupOutcome.NotFound };

            var changes = new List<string>();
            if (command.Name != null)
            {
                string normalized = UserGroup.NormalizeName(command.Name);
                if (normalized != group.NormalizedName)
                {
                    if (await dbContext.UserGroups.AnyAsync(g => g.NormalizedName == normalized && g.Id != id, cancellationToken))
                        return Fail(UserGroupOutcome.DuplicateName, "A group with this name already exists.");
                    group.Name = command.Name.Trim();
                    group.NormalizedName = normalized;
                    changes.Add("name");
                }
                else if (group.Name != command.Name.Trim())
                {
                    group.Name = command.Name.Trim();
                    changes.Add("name");
                }
            }

            if (command.Description != null)
            {
                string d = string.IsNullOrWhiteSpace(command.Description) ? null : command.Description.Trim();
                if (d != group.Description) { group.Description = d; changes.Add("description"); }
            }
            if (command.IsEnabled is bool en && en != group.IsEnabled) { group.IsEnabled = en; changes.Add("isEnabled"); }
            if (command.CanMarkMessagesRead is bool a && a != group.CanMarkMessagesRead) { group.CanMarkMessagesRead = a; changes.Add("canMarkMessagesRead"); }
            if (command.CanDeleteMessages is bool b && b != group.CanDeleteMessages) { group.CanDeleteMessages = b; changes.Add("canDeleteMessages"); }
            if (command.CanViewAllRecipients is bool c && c != group.CanViewAllRecipients) { group.CanViewAllRecipients = c; changes.Add("canViewAllRecipients"); }

            bool membersChanged = false;
            int added = 0, removed = 0;
            if (command.MemberIds != null)
            {
                var memberCheck = await ResolveMembersAsync(command.MemberIds, cancellationToken);
                if (memberCheck.Error != null) return Fail(UserGroupOutcome.Invalid, memberCheck.Error);
                var wanted = new HashSet<Guid>(memberCheck.Ids);
                var toRemove = group.Members.Where(m => !wanted.Contains(m.UserId)).ToList();
                var existing = group.Members.Select(m => m.UserId).ToHashSet();
                var toAdd = wanted.Where(u => !existing.Contains(u)).ToList();
                var now = timeProvider.GetUtcNow().UtcDateTime;
                foreach (var m in toRemove) { group.Members.Remove(m); dbContext.UserGroupMembers.Remove(m); }
                foreach (var u in toAdd) group.Members.Add(new UserGroupMember { UserId = u, AddedAt = now });
                added = toAdd.Count; removed = toRemove.Count;
                membersChanged = added + removed > 0;
            }

            if (changes.Count == 0 && !membersChanged)
                return new UserGroupResult { Outcome = UserGroupOutcome.Succeeded, Group = await GetAsync(id, cancellationToken) };

            group.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
            await dbContext.SaveChangesAsync(cancellationToken);

            if (changes.Count > 0)
                await audit.RecordAsync(Entry(AuditActions.UserGroupUpdated, actorId, group).With("changed", string.Join(",", changes)));
            if (membersChanged)
                await audit.RecordAsync(Entry(AuditActions.UserGroupMembersReplaced, actorId, group).With("added", added).With("removed", removed));
            return new UserGroupResult { Outcome = UserGroupOutcome.Succeeded, Group = await GetAsync(id, cancellationToken) };
        }

        public async Task<UserGroupResult> DeleteAsync(Guid actorId, long id, CancellationToken cancellationToken = default)
        {
            var group = await dbContext.UserGroups.Include(g => g.Members).SingleOrDefaultAsync(g => g.Id == id, cancellationToken);
            if (group == null) return new UserGroupResult { Outcome = UserGroupOutcome.NotFound };
            int members = group.Members.Count;
            dbContext.UserGroups.Remove(group);
            await dbContext.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync(Entry(AuditActions.UserGroupDeleted, actorId, group).With("memberCount", members));
            return new UserGroupResult { Outcome = UserGroupOutcome.Succeeded };
        }

        private static List<string> Validate(UserGroupCommand command, bool requireName)
        {
            var errors = new List<string>();
            if (command == null) { errors.Add("Request body is required."); return errors; }
            if (command.Name == null ? requireName : string.IsNullOrWhiteSpace(command.Name))
                errors.Add("Group name is required.");
            else if (command.Name != null && command.Name.Trim().Length > NameMaxLength)
                errors.Add($"Group name can be at most {NameMaxLength} characters.");
            if (command.Description != null && command.Description.Trim().Length > DescriptionMaxLength)
                errors.Add($"Description can be at most {DescriptionMaxLength} characters.");
            return errors;
        }

        private async Task<(List<Guid> Ids, string Error)> ResolveMembersAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
        {
            var distinct = (ids ?? Array.Empty<Guid>()).Distinct().ToList();
            if (distinct.Count == 0) return (distinct, null);
            int found = await dbContext.AppUsers.CountAsync(u => distinct.Contains(u.Id), cancellationToken);
            return found == distinct.Count ? (distinct, null) : (distinct, "One or more users do not exist.");
        }

        private static UserGroupResult Fail(UserGroupOutcome outcome, string error) => Fail(outcome, new List<string> { error });

        private static UserGroupResult Fail(UserGroupOutcome outcome, IReadOnlyList<string> errors) =>
            new UserGroupResult { Outcome = outcome, Errors = errors };

        private static AuditEntry Entry(string action, Guid actorId, UserGroup group) =>
            new AuditEntry(action).Actor(actorId == Guid.Empty ? null : actorId, null).Target(AuditTargets.UserGroup, group.Id, group.Name);

        private static UserGroupView ToView(UserGroup g) => new UserGroupView
        {
            Id = g.Id, Name = g.Name, Description = g.Description, IsEnabled = g.IsEnabled,
            CanMarkMessagesRead = g.CanMarkMessagesRead, CanDeleteMessages = g.CanDeleteMessages,
            CanViewAllRecipients = g.CanViewAllRecipients, CreatedAt = g.CreatedAt, UpdatedAt = g.UpdatedAt,
            Members = g.Members.Where(m => m.User != null).OrderBy(m => m.User.UserName)
                .Select(m => new UserGroupMemberView { UserId = m.UserId, UserName = m.User.UserName, DisplayName = m.User.DisplayName }).ToList(),
        };
    }
}
