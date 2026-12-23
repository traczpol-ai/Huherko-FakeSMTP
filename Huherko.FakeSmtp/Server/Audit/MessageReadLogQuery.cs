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
    /// <summary>Kryteria przeglądania logu odczytów wiadomości (ADR-088). Wszystkie opcjonalne; łączone AND.</summary>
    public sealed class MessageReadLogQuery
    {
        public const int DefaultPageSize = 50;
        public const int MaxPageSize = 200;

        public static readonly string[] Kinds = { MessageReadAudit.Kinds.View, MessageReadAudit.Kinds.List, MessageReadAudit.Kinds.Fetch, MessageReadAudit.Kinds.Export };

        public DateTime? From { get; set; }
        public DateTime? To { get; set; }

        /// <summary>Part of the login of the reader (upper and lower case are the same).</summary>
        public string Actor { get; set; }

        public string Kind { get; set; }
        public string Channel { get; set; }
        public string SourceIp { get; set; }

        /// <summary>Only reads of an administrator outside of the own scope (true) or without them (false).</summary>
        public bool? AdminOnly { get; set; }

        public string Mailbox { get; set; }
        public string Folder { get; set; }

        /// <summary>Exact identifier of the message.</summary>
        public string MessageId { get; set; }

        /// <summary>Part of the subject or the sender.</summary>
        public string Text { get; set; }

        /// <summary>Part of a recipient address (envelope); only entries written since this field exists.</summary>
        public string Recipient { get; set; }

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
                errors["pageSize"] = new[] { $"Page size must be 1 to {MaxPageSize}." };
            }

            if (From.HasValue && To.HasValue && From > To)
            {
                errors["from"] = new[] { "The start of the range is later than its end." };
            }

            if (!string.IsNullOrEmpty(Kind) && !Kinds.Contains(Kind))
            {
                errors["kind"] = new[] { "Allowed kinds: " + string.Join(", ", Kinds) + "." };
            }

            foreach (var (name, value) in new[] { ("actor", Actor), ("sourceIp", SourceIp), ("channel", Channel), ("mailbox", Mailbox), ("folder", Folder), ("messageId", MessageId), ("text", Text), ("recipient", Recipient) })
            {
                if (value?.Length > 200)
                {
                    errors[name] = new[] { "The value can have at most 200 characters." };
                }
            }

            return errors;
        }

        public IQueryable<MessageReadEvent> Apply(IQueryable<MessageReadEvent> query)
        {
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

            if (!string.IsNullOrWhiteSpace(Actor))
            {
                string actor = Actor.Trim().ToLower();
                query = query.Where(e => e.ActorName != null && e.ActorName.ToLower().Contains(actor));
            }

            if (!string.IsNullOrEmpty(Kind))
            {
                query = query.Where(e => e.Kind == Kind);
            }

            if (!string.IsNullOrWhiteSpace(Channel))
            {
                query = query.Where(e => e.Channel == Channel);
            }

            if (!string.IsNullOrWhiteSpace(SourceIp))
            {
                string ip = SourceIp.Trim();
                query = query.Where(e => e.SourceIp != null && e.SourceIp.StartsWith(ip));
            }

            if (AdminOnly.HasValue)
            {
                bool adminOnly = AdminOnly.Value;
                query = query.Where(e => e.AdminOnly == adminOnly);
            }

            if (!string.IsNullOrWhiteSpace(Mailbox))
            {
                string mailbox = Mailbox.Trim();
                query = query.Where(e => e.Mailbox == mailbox);
            }

            if (!string.IsNullOrWhiteSpace(Folder))
            {
                string folder = Folder.Trim();
                query = query.Where(e => e.Folder == folder);
            }

            if (!string.IsNullOrWhiteSpace(MessageId))
            {
                string id = MessageId.Trim();
                query = query.Where(e => e.MessageId == id || (e.DetailsJson != null && e.DetailsJson.Contains(id)));
            }

            if (!string.IsNullOrWhiteSpace(Text))
            {
                string text = Text.Trim().ToLower();
                query = query.Where(e => (e.Subject != null && e.Subject.ToLower().Contains(text)) || (e.FromAddress != null && e.FromAddress.ToLower().Contains(text)));
            }

            if (!string.IsNullOrWhiteSpace(Recipient))
            {
                string recipient = Recipient.Trim().ToLower();
                query = query.Where(e => e.DetailsJson != null && e.DetailsJson.ToLower().Contains(recipient));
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

    public sealed class MessageReadEventView
    {
        public long Id { get; init; }
        public DateTime Timestamp { get; init; }
        public Guid? ActorUserId { get; init; }
        public string ActorName { get; init; }
        public string Channel { get; init; }
        public string SourceIp { get; init; }
        public string Kind { get; init; }
        public bool AdminOnly { get; init; }
        public int MessageCount { get; init; }
        public string MessageId { get; init; }
        public string Mailbox { get; init; }
        public string Folder { get; init; }
        public DateTime? ReceivedDate { get; init; }
        public string FromAddress { get; init; }
        public string Subject { get; init; }
        public JsonElement? Details { get; init; }

        /// <summary>Recipients (envelope) of a single-message entry; null for older entries and for bulk entries.</summary>
        public string Recipients { get; init; }

        public static MessageReadEventView From(MessageReadEvent e) => new()
        {
            Id = e.Id,
            Timestamp = DateTime.SpecifyKind(e.Timestamp, DateTimeKind.Utc),
            ActorUserId = e.ActorUserId,
            ActorName = e.ActorName,
            Channel = e.Channel,
            SourceIp = e.SourceIp,
            Kind = e.Kind,
            AdminOnly = e.AdminOnly,
            MessageCount = e.MessageCount,
            MessageId = e.MessageId,
            Mailbox = e.Mailbox,
            Folder = e.Folder,
            ReceivedDate = e.ReceivedDate.HasValue ? DateTime.SpecifyKind(e.ReceivedDate.Value, DateTimeKind.Utc) : null,
            FromAddress = e.FromAddress,
            Subject = e.Subject,
            Details = ParseDetails(e.DetailsJson),
            Recipients = ParseDetails(e.DetailsJson) is { ValueKind: JsonValueKind.Object } d && d.TryGetProperty("to", out var to) && to.ValueKind == JsonValueKind.String ? to.GetString() : null,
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

    public sealed class MessageReadLogPage
    {
        public IReadOnlyList<MessageReadEventView> Items { get; init; }
        public int Total { get; init; }
        public int Page { get; init; }
        public int PageSize { get; init; }
    }

    public sealed class MessageReadLogFilterOptions
    {
        public IReadOnlyList<string> Kinds { get; init; }
        public IReadOnlyList<string> Channels { get; init; }
    }

    /// <summary>Odczyt logu odczytów dla administratora (ADR-088). Tylko odczyt.</summary>
    public sealed class MessageReadLogReader
    {
        public const int MaxExportRows = 50000;

        private readonly FakeSmtpDbContext dbContext;

        public MessageReadLogReader(FakeSmtpDbContext dbContext)
        {
            this.dbContext = dbContext;
        }

        public static MessageReadLogFilterOptions FilterOptions { get; } = new()
        {
            Kinds = MessageReadLogQuery.Kinds,
            Channels = new[] { AuditChannels.Web, AuditChannels.Api, AuditChannels.Imap, AuditChannels.Pop3 },
        };

        public async Task<MessageReadLogPage> SearchAsync(MessageReadLogQuery query, CancellationToken cancellationToken = default)
        {
            IQueryable<MessageReadEvent> filtered = query.Apply(dbContext.MessageReadEvents.AsNoTracking());
            int total = await filtered.CountAsync(cancellationToken);
            List<MessageReadEvent> rows = await filtered.OrderByDescending(e => e.Id)
                .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize)
                .ToListAsync(cancellationToken);
            return new MessageReadLogPage
            {
                Items = rows.Select(MessageReadEventView.From).ToList(),
                Total = total,
                Page = query.Page,
                PageSize = query.PageSize,
            };
        }

        /// <summary>CSV (UTF-8, RFC 4180), najnowsze najpierw, najwyżej <see cref="MaxExportRows"/> wierszy.</summary>
        public async Task<(string Csv, int Rows, bool Truncated)> ExportCsvAsync(MessageReadLogQuery query, CancellationToken cancellationToken = default)
        {
            IQueryable<MessageReadEvent> filtered = query.Apply(dbContext.MessageReadEvents.AsNoTracking()).OrderByDescending(e => e.Id);
            List<MessageReadEvent> rows = await filtered.Take(MaxExportRows + 1).ToListAsync(cancellationToken);
            bool truncated = rows.Count > MaxExportRows;
            if (truncated)
            {
                rows.RemoveAt(rows.Count - 1);
            }

            var sb = new StringBuilder();
            sb.Append("Id,TimestampUtc,ActorUserId,ActorName,Channel,SourceIp,Kind,AdminOnly,MessageCount,MessageId,Mailbox,Folder,ReceivedDateUtc,From,To,Subject,Details\r\n");
            foreach (MessageReadEvent e in rows)
            {
                sb.Append(e.Id.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(AuditReader.Csv(DateTime.SpecifyKind(e.Timestamp, DateTimeKind.Utc).ToString("o", CultureInfo.InvariantCulture))).Append(',')
                    .Append(AuditReader.Csv(e.ActorUserId?.ToString())).Append(',')
                    .Append(AuditReader.Csv(e.ActorName)).Append(',')
                    .Append(AuditReader.Csv(e.Channel)).Append(',')
                    .Append(AuditReader.Csv(e.SourceIp)).Append(',')
                    .Append(AuditReader.Csv(e.Kind)).Append(',')
                    .Append(e.AdminOnly ? "true" : "false").Append(',')
                    .Append(e.MessageCount.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(AuditReader.Csv(e.MessageId)).Append(',')
                    .Append(AuditReader.Csv(e.Mailbox)).Append(',')
                    .Append(AuditReader.Csv(e.Folder)).Append(',')
                    .Append(AuditReader.Csv(e.ReceivedDate.HasValue ? DateTime.SpecifyKind(e.ReceivedDate.Value, DateTimeKind.Utc).ToString("o", CultureInfo.InvariantCulture) : null)).Append(',')
                    .Append(AuditReader.Csv(e.FromAddress)).Append(',')
                    .Append(AuditReader.Csv(MessageReadEventView.From(e).Recipients)).Append(',')
                    .Append(AuditReader.Csv(e.Subject)).Append(',')
                    .Append(AuditReader.Csv(e.DetailsJson)).Append("\r\n");
            }

            return (sb.ToString(), rows.Count, truncated);
        }
    }
}
