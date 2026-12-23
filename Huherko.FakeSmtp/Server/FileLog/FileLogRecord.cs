using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Service;

namespace Huherko.FakeSmtp.Server.FileLog
{
    /// <summary>ADR-093: the logs written to files. The name is part of the file name.</summary>
    public static class FileLogNames
    {
        public const string Server = "server";
        public const string Audit = "audit";
        public const string Read = "read";
        public const string SmtpSession = "smtp-session";
        public const string Csp = "csp";

        public static readonly IReadOnlyList<string> All = [Server, Audit, Read, SmtpSession, Csp];
    }

    public enum FileLogSeverity
    {
        Debug,
        Information,
        Warning,
        Error,
        Critical,
    }

    /// <summary>
    /// ADR-093: one event of any log, before it is written in the chosen format. It holds what an administrator sees in the panel:
    /// no message content, no SMTP transcript, no passwords and no tokens.
    /// </summary>
    public sealed class FileLogRecord
    {
        public DateTime TimestampUtc { get; init; }
        public string Log { get; init; }
        public FileLogSeverity Severity { get; init; } = FileLogSeverity.Information;

        /// <summary>Stable name of the event, for example <c>auth.login.failed</c>; the field that rules filter by.</summary>
        public string Action { get; init; }

        /// <summary><c>Success</c>, <c>Failure</c>, <c>Denied</c> or null.</summary>
        public string Outcome { get; init; }
        public string Message { get; init; }
        public string UserName { get; init; }
        public Guid? UserId { get; init; }
        public string Channel { get; init; }
        public string SourceIp { get; init; }
        public string TargetType { get; init; }
        public string TargetId { get; init; }
        public string TargetName { get; init; }
        public string Logger { get; init; }
        public string Exception { get; init; }

        /// <summary>Other fields: a text, a number or a bool under a snake_case name.</summary>
        public IReadOnlyList<KeyValuePair<string, object>> Details { get; init; } = [];

        public static FileLogRecord FromAudit(AuditEvent row) => new()
        {
            TimestampUtc = AsUtc(row.Timestamp),
            Log = FileLogNames.Audit,
            Severity = row.Outcome == nameof(Audit.AuditOutcome.Success) ? FileLogSeverity.Information : FileLogSeverity.Warning,
            Action = row.Action,
            Outcome = row.Outcome,
            Message = Sentence(row.Action, row.Outcome, row.ActorName, row.TargetName ?? row.TargetId),
            UserName = row.ActorName,
            UserId = row.ActorUserId,
            Channel = row.Channel,
            SourceIp = row.SourceIp,
            TargetType = row.TargetType,
            TargetId = row.TargetId,
            TargetName = row.TargetName,
            Details = ParseDetails(row.DetailsJson),
        };

        public static FileLogRecord FromRead(MessageReadEvent row)
        {
            var details = new List<KeyValuePair<string, object>>
            {
                new("admin_only", row.AdminOnly),
                new("message_count", row.MessageCount),
                new("mailbox", row.Mailbox),
                new("folder", row.Folder),
                new("received_date", row.ReceivedDate is DateTime received ? Iso(AsUtc(received)) : null),
                new("from", row.FromAddress),
            };
            details.AddRange(ParseDetails(row.DetailsJson));
            return new FileLogRecord
            {
                TimestampUtc = AsUtc(row.Timestamp),
                Log = FileLogNames.Read,
                Action = "message.read." + row.Kind,
                Outcome = nameof(Audit.AuditOutcome.Success),
                Message = Sentence("message.read." + row.Kind, null, row.ActorName, row.Subject ?? row.Mailbox),
                UserName = row.ActorName,
                UserId = row.ActorUserId,
                Channel = row.Channel,
                SourceIp = row.SourceIp,
                TargetType = Audit.AuditTargets.Message,
                TargetId = row.MessageId,
                TargetName = row.Subject,
                Details = details,
            };
        }

        public static FileLogRecord FromServerLog(LogEntry entry) => new()
        {
            TimestampUtc = entry.TimestampUtc,
            Log = FileLogNames.Server,
            Severity = entry.Level switch
            {
                "Verbose" or "Debug" => FileLogSeverity.Debug,
                "Warning" => FileLogSeverity.Warning,
                "Error" => FileLogSeverity.Error,
                "Fatal" => FileLogSeverity.Critical,
                _ => FileLogSeverity.Information,
            },
            Action = "server.log",
            Message = entry.Message,
            Logger = entry.Source,
            Exception = string.IsNullOrEmpty(entry.Exception) ? null : entry.Exception,
        };

        public static FileLogRecord FromCsp(string violation, DateTime utcNow) => new()
        {
            TimestampUtc = utcNow,
            Log = FileLogNames.Csp,
            Severity = FileLogSeverity.Warning,
            Action = "csp.violation",
            Message = violation,
        };

        /// <summary>An event about the log files themselves; it goes to the server log file.</summary>
        public static FileLogRecord Marker(string action, string message, FileLogSeverity severity, DateTime utcNow, params KeyValuePair<string, object>[] details) => new()
        {
            TimestampUtc = utcNow,
            Log = FileLogNames.Server,
            Severity = severity,
            Action = action,
            Message = message,
            Logger = typeof(FileLogService).FullName,
            Details = details,
        };

        internal static DateTime AsUtc(DateTime value) =>
            value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);

        internal static string Iso(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

        private static string Sentence(string action, string outcome, string actor, string target)
        {
            var text = new StringBuilder(action);
            if (outcome != null) text.Append(' ').Append(outcome);
            if (!string.IsNullOrEmpty(actor)) text.Append(" by ").Append(actor);
            if (!string.IsNullOrEmpty(target)) text.Append(": ").Append(target);
            return text.ToString();
        }

        private static List<KeyValuePair<string, object>> ParseDetails(string json)
        {
            var result = new List<KeyValuePair<string, object>>();
            if (string.IsNullOrEmpty(json))
            {
                return result;
            }

            using JsonDocument document = JsonDocument.Parse(json);
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                object value = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Number => property.Value.TryGetInt64(out long whole) ? whole : property.Value.GetDouble(),
                    // One line of flat fields: Microsoft Sentinel, for example, does not accept nested values.
                    JsonValueKind.Array => string.Join("; ", property.Value.EnumerateArray().Select(i => i.ToString())),
                    _ => null,
                };
                result.Add(new(SnakeCase(property.Name), value));
            }

            return result;
        }

        internal static string SnakeCase(string name)
        {
            var text = new StringBuilder(name.Length + 4);
            for (int i = 0; i < name.Length; i++)
            {
                if (char.IsUpper(name[i]) && i > 0 && !char.IsUpper(name[i - 1]))
                {
                    text.Append('_');
                }

                text.Append(char.ToLowerInvariant(name[i]));
            }

            return text.ToString();
        }
    }
}
