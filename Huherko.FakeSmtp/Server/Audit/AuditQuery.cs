using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Audit
{
    /// <summary>Kryteria przeglądania audit logu (etap 14). Wszystkie opcjonalne; łączone AND.</summary>
    public sealed class AuditSearchQuery
    {
        public const int DefaultPageSize = 50;
        public const int MaxPageSize = 200;

        public DateTime? From { get; set; }
        public DateTime? To { get; set; }
        public string Category { get; set; }
        public string Action { get; set; }
        public string Outcome { get; set; }

        /// <summary>Part of the login of the actor (upper and lower case are the same).</summary>
        public string Actor { get; set; }

        /// <summary>Part of the name of the target, or its exact identifier.</summary>
        public string Target { get; set; }

        public string TargetType { get; set; }

        public string SourceIp { get; set; }

        public string Channel { get; set; }

        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = DefaultPageSize;

        public IDictionary<string, string[]> Validate()
        {
            var errors = new Dictionary<string, string[]>();
            if (Page < 1)
            {
                errors["page"] = new[] { "The page number starts at 1." };
            }

            if (PageSize < 1 || PageSize > MaxPageSize)
            {
                errors["pageSize"] = new[] { $"The page size must be between 1 and {MaxPageSize}." };
            }

            if (From.HasValue && To.HasValue && From > To)
            {
                errors["from"] = new[] { "The start of the range is later than its end." };
            }

            if (!string.IsNullOrEmpty(Category) && !AuditActions.Categories.Contains(Category))
            {
                errors["category"] = new[] { "Allowed categories: " + string.Join(", ", AuditActions.Categories) + "." };
            }

            if (!string.IsNullOrEmpty(Action) && !AuditActions.All.Contains(Action))
            {
                errors["action"] = new[] { "Unknown event." };
            }

            if (!string.IsNullOrEmpty(Outcome) && !Enum.GetNames<AuditOutcome>().Contains(Outcome))
            {
                errors["outcome"] = new[] { "Allowed outcomes: " + string.Join(", ", Enum.GetNames<AuditOutcome>()) + "." };
            }

            foreach (var (name, value) in new[] { ("actor", Actor), ("target", Target), ("sourceIp", SourceIp), ("targetType", TargetType), ("channel", Channel) })
            {
                if (value?.Length > 200)
                {
                    errors[name] = new[] { "The value can have at most 200 characters." };
                }
            }

            return errors;
        }

        public IQueryable<AuditEvent> Apply(IQueryable<AuditEvent> query)
        {
            // message.admin_read belongs to the Read log, not to the Audit view (older installations may still hold such rows).
            query = query.Where(e => e.Action != AuditActions.MessageAdminRead);

            if (From.HasValue)
            {
                DateTime from = ToUtc(From.Value);
                query = query.Where(e => e.Timestamp >= from);
            }

            if (To.HasValue)
            {
                DateTime to = ToUtc(To.Value);
                query = query.Where(e => e.Timestamp <= to);
            }

            if (!string.IsNullOrEmpty(Category))
            {
                query = query.Where(e => e.Category == Category);
            }

            if (!string.IsNullOrEmpty(Action))
            {
                query = query.Where(e => e.Action == Action);
            }

            if (!string.IsNullOrEmpty(Outcome))
            {
                query = query.Where(e => e.Outcome == Outcome);
            }

            if (!string.IsNullOrWhiteSpace(Actor))
            {
                string actor = Actor.Trim().ToLower();
                query = query.Where(e => e.ActorName != null && e.ActorName.ToLower().Contains(actor));
            }

            if (!string.IsNullOrWhiteSpace(Target))
            {
                string target = Target.Trim();
                string targetLower = target.ToLower();
                query = query.Where(e => e.TargetId == target || (e.TargetName != null && e.TargetName.ToLower().Contains(targetLower)));
            }

            if (!string.IsNullOrWhiteSpace(TargetType))
            {
                query = query.Where(e => e.TargetType == TargetType);
            }

            if (!string.IsNullOrWhiteSpace(SourceIp))
            {
                string ip = SourceIp.Trim();
                query = query.Where(e => e.SourceIp != null && e.SourceIp.StartsWith(ip));
            }

            if (!string.IsNullOrWhiteSpace(Channel))
            {
                query = query.Where(e => e.Channel == Channel);
            }

            return query;
        }

        private static DateTime ToUtc(DateTime value) => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
    }

    public sealed class AuditEventView
    {
        public long Id { get; init; }
        public DateTime Timestamp { get; init; }
        public string Category { get; init; }
        public string Action { get; init; }
        public string Outcome { get; init; }
        public Guid? ActorUserId { get; init; }
        public string ActorName { get; init; }
        public string Channel { get; init; }
        public string SourceIp { get; init; }
        public string TargetType { get; init; }
        public string TargetId { get; init; }
        public string TargetName { get; init; }

        /// <summary>Details as a JSON object (null if there are none).</summary>
        public JsonElement? Details { get; init; }

        public static AuditEventView From(AuditEvent e) => new()
        {
            Id = e.Id,
            Timestamp = DateTime.SpecifyKind(e.Timestamp, DateTimeKind.Utc),
            Category = e.Category,
            Action = e.Action,
            Outcome = e.Outcome,
            ActorUserId = e.ActorUserId,
            ActorName = e.ActorName,
            Channel = e.Channel,
            SourceIp = e.SourceIp,
            TargetType = e.TargetType,
            TargetId = e.TargetId,
            TargetName = e.TargetName,
            Details = ParseDetails(e.DetailsJson),
        };

        private static JsonElement? ParseDetails(string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return null;
            }

            try
            {
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    public sealed class AuditPage
    {
        public IReadOnlyList<AuditEventView> Items { get; init; }
        public int Total { get; init; }
        public int Page { get; init; }
        public int PageSize { get; init; }
    }

    public sealed class AuditFilterOptions
    {
        public IReadOnlyList<string> Categories { get; init; }
        public IReadOnlyList<string> Actions { get; init; }
        public IReadOnlyList<string> Outcomes { get; init; }
        public IReadOnlyList<string> Channels { get; init; }
    }

    /// <summary>Odczyt audit logu dla administratora (etap 14, ADR-033). Tylko odczyt.</summary>
    public sealed class AuditReader
    {
        public const int MaxExportRows = 50000;

        private readonly FakeSmtpDbContext dbContext;

        public AuditReader(FakeSmtpDbContext dbContext)
        {
            this.dbContext = dbContext;
        }

        public static AuditFilterOptions FilterOptions { get; } = new()
        {
            Categories = AuditActions.Categories,
            Actions = AuditActions.All.Where(a => a != AuditActions.MessageAdminRead).ToArray(),
            Outcomes = Enum.GetNames<AuditOutcome>(),
            Channels = new[] { AuditChannels.Web, AuditChannels.Api, AuditChannels.Imap, AuditChannels.Pop3, AuditChannels.Cli, AuditChannels.System },
        };

        public async Task<AuditPage> SearchAsync(AuditSearchQuery query, CancellationToken cancellationToken = default)
        {
            IQueryable<AuditEvent> filtered = query.Apply(dbContext.AuditEvents.AsNoTracking());
            int total = await filtered.CountAsync(cancellationToken);
            List<AuditEvent> rows = await filtered.OrderByDescending(e => e.Id)
                .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize)
                .ToListAsync(cancellationToken);
            return new AuditPage
            {
                Items = rows.Select(AuditEventView.From).ToList(),
                Total = total,
                Page = query.Page,
                PageSize = query.PageSize,
            };
        }

        public async Task<AuditEventView> GetAsync(long id, CancellationToken cancellationToken = default)
        {
            AuditEvent row = await dbContext.AuditEvents.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
            return row == null ? null : AuditEventView.From(row);
        }

        /// <summary>CSV (UTF-8, RFC 4180), najnowsze najpierw, najwyżej <see cref="MaxExportRows"/> wierszy.</summary>
        public async Task<(string Csv, int Rows, bool Truncated)> ExportCsvAsync(AuditSearchQuery query, CancellationToken cancellationToken = default)
        {
            IQueryable<AuditEvent> filtered = query.Apply(dbContext.AuditEvents.AsNoTracking()).OrderByDescending(e => e.Id);
            List<AuditEvent> rows = await filtered.Take(MaxExportRows + 1).ToListAsync(cancellationToken);
            bool truncated = rows.Count > MaxExportRows;
            if (truncated)
            {
                rows.RemoveAt(rows.Count - 1);
            }

            var sb = new StringBuilder();
            sb.Append("Id,TimestampUtc,Category,Action,Outcome,ActorUserId,ActorName,Channel,SourceIp,TargetType,TargetId,TargetName,Details\r\n");
            foreach (AuditEvent e in rows)
            {
                sb.Append(e.Id.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(Csv(DateTime.SpecifyKind(e.Timestamp, DateTimeKind.Utc).ToString("o", CultureInfo.InvariantCulture))).Append(',')
                    .Append(Csv(e.Category)).Append(',')
                    .Append(Csv(e.Action)).Append(',')
                    .Append(Csv(e.Outcome)).Append(',')
                    .Append(Csv(e.ActorUserId?.ToString())).Append(',')
                    .Append(Csv(e.ActorName)).Append(',')
                    .Append(Csv(e.Channel)).Append(',')
                    .Append(Csv(e.SourceIp)).Append(',')
                    .Append(Csv(e.TargetType)).Append(',')
                    .Append(Csv(e.TargetId)).Append(',')
                    .Append(Csv(e.TargetName)).Append(',')
                    .Append(Csv(e.DetailsJson)).Append("\r\n");
            }

            return (sb.ToString(), rows.Count, truncated);
        }

        /// <summary>
        /// Pole CSV w cudzysłowie. Wartość zaczynająca się od <c>= + - @</c>, tabulatora albo CR dostaje apostrof,
        /// żeby arkusz nie potraktował jej jako formuły (nazwy, tematy i adresy pochodzą od użytkowników).
        /// </summary>
        public static string Csv(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            if ("=+-@\t\r".IndexOf(value[0]) >= 0)
            {
                value = "'" + value;
            }

            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
    }
}
