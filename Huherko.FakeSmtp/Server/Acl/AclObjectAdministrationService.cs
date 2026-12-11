using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;
using Microsoft.EntityFrameworkCore;

namespace Huherko.FakeSmtp.Server.Acl
{
    public enum AclObjectOutcome { Succeeded, NotFound, Invalid, DuplicateName, InUse }

    public sealed class AclObjectResult
    {
        public AclObjectOutcome Outcome { get; init; }
        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
        public AclObjectGroupView Group { get; init; }
        public bool Succeeded => Outcome == AclObjectOutcome.Succeeded;
    }

    public sealed class AclObjectGroupView
    {
        public long Id { get; init; }
        public string Name { get; init; }
        public string Description { get; init; }
        public string Kind { get; init; }
        public int EntryCount { get; init; }
        /// <summary>Liczba reguł dostępu odwołujących się do grupy.</summary>
        public int UsedByRules { get; init; }
        public IReadOnlyList<string> Entries { get; init; } = Array.Empty<string>();
        public DateTime CreatedAt { get; init; }
        public DateTime? UpdatedAt { get; init; }
    }

    public sealed class AclObjectCommand
    {
        public string Name { get; init; }
        public string Description { get; init; }
        /// <summary>Ip, Email albo Domain; wymagane przy tworzeniu, niezmienne później.</summary>
        public string Kind { get; init; }
        /// <summary>Gdy podane, zastępuje wszystkie wpisy.</summary>
        public IReadOnlyList<string> Entries { get; init; }
    }

    public interface IAclObjectAdministrationService
    {
        Task<IReadOnlyList<AclObjectGroupView>> ListAsync(CancellationToken cancellationToken = default);
        Task<AclObjectGroupView> GetAsync(long id, CancellationToken cancellationToken = default);
        Task<AclObjectResult> CreateAsync(Guid actorId, AclObjectCommand command, CancellationToken cancellationToken = default);
        Task<AclObjectResult> UpdateAsync(Guid actorId, long id, AclObjectCommand command, CancellationToken cancellationToken = default);
        Task<AclObjectResult> DeleteAsync(Guid actorId, long id, CancellationToken cancellationToken = default);
    }

    /// <summary>ADR-055: administracja grupami obiektów ACL (walidacja wpisów, wykrywanie duplikatów, audyt).</summary>
    public sealed class AclObjectAdministrationService : IAclObjectAdministrationService
    {
        public const int MaxGroups = 500;
        public const int MaxEntries = 5000;

        private readonly FakeSmtpDbContext dbContext;
        private readonly TimeProvider timeProvider;
        private readonly IAuditLog audit;

        public AclObjectAdministrationService(FakeSmtpDbContext dbContext, TimeProvider timeProvider = null, IAuditLog audit = null)
        {
            this.dbContext = dbContext;
            this.timeProvider = timeProvider ?? TimeProvider.System;
            this.audit = audit ?? NullAuditLog.Instance;
        }

        public async Task<IReadOnlyList<AclObjectGroupView>> ListAsync(CancellationToken cancellationToken = default)
        {
            var groups = await dbContext.AclObjectGroups.AsNoTracking().Include(g => g.Entries).OrderBy(g => g.NormalizedName).ToListAsync(cancellationToken);
            var usage = await UsageAsync(cancellationToken);
            return groups.Select(g => ToView(g, usage, includeEntries: false)).ToList();
        }

        public async Task<AclObjectGroupView> GetAsync(long id, CancellationToken cancellationToken = default)
        {
            var group = await dbContext.AclObjectGroups.AsNoTracking().Include(g => g.Entries).SingleOrDefaultAsync(g => g.Id == id, cancellationToken);
            return group == null ? null : ToView(group, await UsageAsync(cancellationToken), includeEntries: true);
        }

        public async Task<AclObjectResult> CreateAsync(Guid actorId, AclObjectCommand command, CancellationToken cancellationToken = default)
        {
            var errors = ValidateName(command, requireName: true);
            AclObjectKind kind = default;
            bool kindOk = command?.Kind != null && Enum.TryParse(command.Kind, true, out kind) && Enum.IsDefined(kind)
                && !int.TryParse(command.Kind, out _) && !command.Kind.Contains(',');
            if (!kindOk)
            {
                errors.Add("Kind must be Ip, Email or Domain.");
            }

            if (errors.Count > 0) return Fail(AclObjectOutcome.Invalid, errors);

            string normalizedName = AclObjectGroup.NormalizeName(command.Name);
            if (await dbContext.AclObjectGroups.AnyAsync(g => g.NormalizedName == normalizedName, cancellationToken))
                return Fail(AclObjectOutcome.DuplicateName, "An object group with this name already exists.");
            if (await dbContext.AclObjectGroups.CountAsync(cancellationToken) >= MaxGroups)
                return Fail(AclObjectOutcome.Invalid, $"At most {MaxGroups} object groups are allowed.");

            var (values, entryErrors) = NormalizeEntries(kind, command.Entries ?? Array.Empty<string>());
            if (entryErrors.Count > 0) return Fail(AclObjectOutcome.Invalid, entryErrors);

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var group = new AclObjectGroup
            {
                Name = command.Name.Trim(),
                NormalizedName = normalizedName,
                Description = string.IsNullOrWhiteSpace(command.Description) ? null : command.Description.Trim(),
                Kind = kind,
                CreatedAt = now,
            };
            foreach (string v in values) group.Entries.Add(new AclObjectEntry { Value = v, CreatedAt = now });
            dbContext.AclObjectGroups.Add(group);
            await dbContext.SaveChangesAsync(cancellationToken);

            await audit.RecordAsync(Entry(AuditActions.AclObjectGroupCreated, actorId, group).With("kind", kind.ToString()).With("entryCount", values.Count));
            return new AclObjectResult { Outcome = AclObjectOutcome.Succeeded, Group = await GetAsync(group.Id, cancellationToken) };
        }

        public async Task<AclObjectResult> UpdateAsync(Guid actorId, long id, AclObjectCommand command, CancellationToken cancellationToken = default)
        {
            if (command == null) return Fail(AclObjectOutcome.Invalid, "Request body is required.");
            var errors = ValidateName(command, requireName: false);
            if (errors.Count > 0) return Fail(AclObjectOutcome.Invalid, errors);

            var group = await dbContext.AclObjectGroups.Include(g => g.Entries).SingleOrDefaultAsync(g => g.Id == id, cancellationToken);
            if (group == null) return new AclObjectResult { Outcome = AclObjectOutcome.NotFound };

            if (command.Kind != null && !string.Equals(command.Kind, group.Kind.ToString(), StringComparison.OrdinalIgnoreCase))
                return Fail(AclObjectOutcome.Invalid, "The kind of an object group cannot be changed.");

            var changes = new List<string>();
            if (command.Name != null)
            {
                string normalized = AclObjectGroup.NormalizeName(command.Name);
                if (normalized != group.NormalizedName)
                {
                    if (await dbContext.AclObjectGroups.AnyAsync(g => g.NormalizedName == normalized && g.Id != id, cancellationToken))
                        return Fail(AclObjectOutcome.DuplicateName, "An object group with this name already exists.");

                    // Odwołania z reguł są po nazwie: zmiana nazwy używanej grupy zerwałaby je po cichu.
                    int uses = (await UsageAsync(cancellationToken)).GetValueOrDefault(group.NormalizedName);
                    if (uses > 0)
                        return Fail(AclObjectOutcome.InUse, $"The group is used by {uses} access rule(s); remove the references before renaming it.");
                    group.NormalizedName = normalized;
                    changes.Add("name");
                }

                if (group.Name != command.Name.Trim()) { group.Name = command.Name.Trim(); if (!changes.Contains("name")) changes.Add("name"); }
            }

            if (command.Description != null)
            {
                string d = string.IsNullOrWhiteSpace(command.Description) ? null : command.Description.Trim();
                if (d != group.Description) { group.Description = d; changes.Add("description"); }
            }

            int added = 0, removed = 0;
            if (command.Entries != null)
            {
                var (values, entryErrors) = NormalizeEntries(group.Kind, command.Entries);
                if (entryErrors.Count > 0) return Fail(AclObjectOutcome.Invalid, entryErrors);

                var wanted = new HashSet<string>(values, StringComparer.Ordinal);
                var toRemove = group.Entries.Where(e => !wanted.Contains(e.Value)).ToList();
                var existing = group.Entries.Select(e => e.Value).ToHashSet(StringComparer.Ordinal);
                var toAdd = values.Where(v => !existing.Contains(v)).ToList();
                var now = timeProvider.GetUtcNow().UtcDateTime;
                foreach (var e in toRemove) { group.Entries.Remove(e); dbContext.AclObjectEntries.Remove(e); }
                foreach (string v in toAdd) group.Entries.Add(new AclObjectEntry { Value = v, CreatedAt = now });
                added = toAdd.Count;
                removed = toRemove.Count;
            }

            if (changes.Count == 0 && added + removed == 0)
                return new AclObjectResult { Outcome = AclObjectOutcome.Succeeded, Group = await GetAsync(id, cancellationToken) };

            group.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
            await dbContext.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync(Entry(AuditActions.AclObjectGroupUpdated, actorId, group)
                .With("changed", string.Join(",", changes)).With("added", added).With("removed", removed));
            return new AclObjectResult { Outcome = AclObjectOutcome.Succeeded, Group = await GetAsync(id, cancellationToken) };
        }

        public async Task<AclObjectResult> DeleteAsync(Guid actorId, long id, CancellationToken cancellationToken = default)
        {
            var group = await dbContext.AclObjectGroups.Include(g => g.Entries).SingleOrDefaultAsync(g => g.Id == id, cancellationToken);
            if (group == null) return new AclObjectResult { Outcome = AclObjectOutcome.NotFound };

            int uses = (await UsageAsync(cancellationToken)).GetValueOrDefault(group.NormalizedName);
            if (uses > 0)
                return Fail(AclObjectOutcome.InUse, $"The group is used by {uses} access rule(s); remove the references before deleting it.");

            int entries = group.Entries.Count;
            dbContext.AclObjectGroups.Remove(group);
            await dbContext.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync(Entry(AuditActions.AclObjectGroupDeleted, actorId, group).With("entryCount", entries));
            return new AclObjectResult { Outcome = AclObjectOutcome.Succeeded };
        }

        /// <summary>Liczba reguł dostępu (dowolnego użytkownika) odwołujących się do grupy, po znormalizowanej nazwie.</summary>
        private async Task<Dictionary<string, int>> UsageAsync(CancellationToken cancellationToken)
        {
            var values = await dbContext.AccessRules.AsNoTracking().Where(r => r.Value.StartsWith("$")).Select(r => r.Value).ToListAsync(cancellationToken);
            return values.Where(v => AclObjects.TryParseReference(v, out _))
                .GroupBy(v => AclObjectGroup.NormalizeName(v.Substring(1))).ToDictionary(g => g.Key, g => g.Count());
        }

        private static List<string> ValidateName(AclObjectCommand command, bool requireName)
        {
            var errors = new List<string>();
            if (command == null) { errors.Add("Request body is required."); return errors; }
            if (command.Name == null ? requireName : string.IsNullOrWhiteSpace(command.Name))
                errors.Add("Group name is required.");
            else if (command.Name != null && (command.Name.Trim().Length > AclObjectModelConfigurationLimits.NameMaxLength || command.Name.Any(char.IsControl)))
                errors.Add($"Group name can have at most {AclObjectModelConfigurationLimits.NameMaxLength} characters and no control characters.");
            if (command.Description != null && command.Description.Trim().Length > AclObjectModelConfigurationLimits.DescriptionMaxLength)
                errors.Add($"Description can have at most {AclObjectModelConfigurationLimits.DescriptionMaxLength} characters.");
            return errors;
        }

        private static (List<string> Values, List<string> Errors) NormalizeEntries(AclObjectKind kind, IReadOnlyList<string> raw)
        {
            var values = new List<string>();
            var errors = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (raw.Count > MaxEntries) { errors.Add($"At most {MaxEntries} entries are allowed."); return (values, errors); }

            for (int i = 0; i < raw.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(raw[i])) continue;
                if (!AclObjects.TryNormalizeEntry(kind, raw[i], out string normalized, out string error))
                {
                    errors.Add($"Entry {i + 1} ('{Truncate(raw[i])}'): {error}");
                }
                else if (!seen.Add(normalized))
                {
                    errors.Add($"Entry {i + 1} ('{Truncate(raw[i])}') duplicates '{normalized}'.");
                }
                else
                {
                    values.Add(normalized);
                }
            }

            return (values, errors);
        }

        private static string Truncate(string s) => s.Length <= 60 ? s.Trim() : s.Trim().Substring(0, 60) + "...";

        private static AclObjectResult Fail(AclObjectOutcome outcome, string error) => Fail(outcome, new List<string> { error });

        private static AclObjectResult Fail(AclObjectOutcome outcome, IReadOnlyList<string> errors) => new AclObjectResult { Outcome = outcome, Errors = errors };

        private static AuditEntry Entry(string action, Guid actorId, AclObjectGroup group) =>
            new AuditEntry(action).Actor(actorId == Guid.Empty ? null : actorId, null).Target(AuditTargets.AclObjectGroup, group.Id, group.Name);

        private static AclObjectGroupView ToView(AclObjectGroup g, Dictionary<string, int> usage, bool includeEntries) => new AclObjectGroupView
        {
            Id = g.Id, Name = g.Name, Description = g.Description, Kind = g.Kind.ToString(), EntryCount = g.Entries.Count,
            UsedByRules = usage.GetValueOrDefault(g.NormalizedName),
            Entries = includeEntries ? g.Entries.Select(e => e.Value).OrderBy(v => v, StringComparer.Ordinal).ToList() : Array.Empty<string>(),
            CreatedAt = g.CreatedAt, UpdatedAt = g.UpdatedAt,
        };
    }

    internal static class AclObjectModelConfigurationLimits
    {
        public const int NameMaxLength = 100;
        public const int DescriptionMaxLength = 500;
    }
}
