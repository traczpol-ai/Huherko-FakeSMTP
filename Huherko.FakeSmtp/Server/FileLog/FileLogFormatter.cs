using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.Server.FileLog
{
    /// <summary>
    /// ADR-093: turns a <see cref="FileLogRecord"/> into one line of the chosen format. A line never contains a line break, so a text
    /// from outside (a login, a subject) cannot forge another event, and it is never longer than <see cref="MaxLineBytes"/>.
    /// </summary>
    public sealed class FileLogFormatter
    {
        /// <summary>A Wazuh agent cuts a line at 64 KB and drops JSON that is cut.</summary>
        public const int MaxLineBytes = 60_000;

        private const string Vendor = "Huherko";
        private const string Product = "FakeSMTP";
        private const string ProductId = "huherko-fakesmtp";
        private const string EcsVersion = "8.11.0";
        private const int MaxTextLength = 16_000;

        private static readonly JsonWriterOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        private readonly string host;
        private readonly string version;

        public FileLogFormatter(string host, string version)
        {
            this.host = host;
            this.version = version;
        }

        public static string Extension(FileLogFormat format) => format switch
        {
            FileLogFormat.Json => "json",
            // Not ".json": a pattern for the first format (fakesmtp-*.json) must not match the others.
            FileLogFormat.Ecs => "ecs.ndjson",
            FileLogFormat.Gelf => "gelf.ndjson",
            FileLogFormat.Cef => "cef.log",
            FileLogFormat.Leef => "leef.log",
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };

        /// <summary>The event as UTF-8 with a line feed at the end.</summary>
        public byte[] Format(FileLogRecord record, FileLogFormat format)
        {
            for (int limit = MaxTextLength; ; limit /= 2)
            {
                byte[] line = FormatOnce(record, format, limit);
                if (line.Length <= MaxLineBytes || limit < 100)
                {
                    return line;
                }
            }
        }

        private byte[] FormatOnce(FileLogRecord record, FileLogFormat format, int limit) => format switch
        {
            FileLogFormat.Json => Json(writer => WriteFlat(writer, record, limit)),
            FileLogFormat.Ecs => Json(writer => WriteEcs(writer, record, limit)),
            FileLogFormat.Gelf => Json(writer => WriteGelf(writer, record, limit)),
            FileLogFormat.Cef => Encoding.UTF8.GetBytes(Cef(record, limit) + "\n"),
            FileLogFormat.Leef => Encoding.UTF8.GetBytes(Leef(record, limit) + "\n"),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };

        private static byte[] Json(Action<Utf8JsonWriter> write)
        {
            var buffer = new ArrayBufferWriter<byte>(512);
            using (var writer = new Utf8JsonWriter(buffer, JsonOptions))
            {
                writer.WriteStartObject();
                write(writer);
                writer.WriteEndObject();
            }

            buffer.Write("\n"u8);
            return buffer.WrittenSpan.ToArray();
        }

        /// <summary>
        /// Fields without a name of their own in every format. The names avoid the fixed fields of Wazuh rules (action, id, status, url...)
        /// and the default fields of Splunk (host, source); <c>srcip</c> is the fixed Wazuh field on purpose (GeoIP, active response).
        /// </summary>
        private IEnumerable<KeyValuePair<string, object>> FlatFields(FileLogRecord r)
        {
            yield return new("product", ProductId);
            yield return new("product_version", version);
            yield return new("log_type", r.Log);
            yield return new("severity", SeverityName(r.Severity));
            yield return new("event_action", r.Action);
            yield return new("outcome", r.Outcome?.ToLowerInvariant());
            yield return new("srcip", r.SourceIp);
            yield return new("user_name", r.UserName);
            yield return new("user_id", r.UserId?.ToString());
            yield return new("channel", r.Channel);
            yield return new("target_type", r.TargetType);
            yield return new("target_id", r.TargetId);
            yield return new("target_name", r.TargetName);
            yield return new("logger", r.Logger);
            foreach (var detail in r.Details)
            {
                yield return new("detail_" + detail.Key, detail.Value);
            }
        }

        private void WriteFlat(Utf8JsonWriter writer, FileLogRecord r, int limit)
        {
            writer.WriteString("timestamp", FileLogRecord.Iso(r.TimestampUtc));
            writer.WriteString("hostname", host);
            foreach (var field in FlatFields(r))
            {
                WriteValue(writer, field.Key, field.Value, limit);
            }

            WriteValue(writer, "message", r.Message, limit);
            WriteValue(writer, "exception", r.Exception, limit);
        }

        private void WriteGelf(Utf8JsonWriter writer, FileLogRecord r, int limit)
        {
            writer.WriteString("version", "1.1");
            writer.WriteString("host", host);
            writer.WriteString("short_message", string.IsNullOrWhiteSpace(r.Message) ? r.Action : Clean(r.Message, limit)); // must not be empty
            WriteValue(writer, "full_message", r.Exception, limit);
            writer.WritePropertyName("timestamp");
            writer.WriteRawValue((new DateTimeOffset(r.TimestampUtc).ToUnixTimeMilliseconds() / 1000m).ToString("0.000", CultureInfo.InvariantCulture));
            writer.WriteNumber("level", r.Severity switch
            {
                FileLogSeverity.Critical => 2,
                FileLogSeverity.Error => 3,
                FileLogSeverity.Warning => 4,
                FileLogSeverity.Debug => 7,
                _ => 6,
            });
            foreach (var field in FlatFields(r))
            {
                // A GELF value is a text or a number.
                WriteValue(writer, "_" + field.Key, field.Value is bool flag ? (flag ? "true" : "false") : field.Value, limit);
            }
        }

        private void WriteEcs(Utf8JsonWriter writer, FileLogRecord r, int limit)
        {
            writer.WriteString("@timestamp", FileLogRecord.Iso(r.TimestampUtc));
            WriteValue(writer, "message", r.Message, limit);
            WriteObject(writer, "ecs", limit, ("version", EcsVersion));
            WriteObject(writer, "log", limit, ("level", SeverityName(r.Severity)), ("logger", r.Logger));

            var (category, type) = EcsClassification.Of(r);
            writer.WriteStartObject("event");
            writer.WriteString("kind", "event");
            writer.WriteString("module", "fakesmtp");
            writer.WriteString("dataset", "fakesmtp." + r.Log.Replace('-', '_'));
            WriteValue(writer, "action", r.Action, limit);
            if (category != null)
            {
                writer.WriteStartArray("category");
                writer.WriteStringValue(category);
                writer.WriteEndArray();
                writer.WriteStartArray("type");
                writer.WriteStringValue(type);
                writer.WriteEndArray();
            }

            WriteValue(writer, "outcome", r.Outcome switch
            {
                null => null,
                nameof(Audit.AuditOutcome.Success) => "success",
                _ => "failure", // ECS has no "denied"; the label below keeps it
            }, limit);
            writer.WriteEndObject();

            WriteObject(writer, "service", limit, ("name", ProductId), ("version", version));
            WriteObject(writer, "host", limit, ("name", host));
            WriteObject(writer, "user", limit, ("name", r.UserName), ("id", r.UserId?.ToString()));
            WriteObject(writer, "source", limit, ("ip", IPAddress.TryParse(r.SourceIp, out _) ? r.SourceIp : null));
            WriteObject(writer, "error", limit, ("stack_trace", r.Exception));

            // ECS labels are keywords: always texts, so a field never changes its type in the index.
            var labels = new List<(string, object)>
            {
                ("outcome", r.Outcome?.ToLowerInvariant()), ("channel", r.Channel),
                ("target_type", r.TargetType), ("target_id", r.TargetId), ("target_name", r.TargetName),
            };
            labels.AddRange(r.Details.Select(d => (d.Key, (object)Text(d.Value))));
            WriteObject(writer, "labels", limit, labels.ToArray());
        }

        private string Cef(FileLogRecord r, int limit)
        {
            var line = new StringBuilder("CEF:0");
            foreach (string part in new[] { Vendor, Product, version, r.Action, HeaderName(r), Sev(r.Severity, 1).ToString(CultureInfo.InvariantCulture) })
            {
                line.Append('|').Append(OneLine(part, 500).Replace("\\", "\\\\").Replace("|", "\\|"));
            }

            line.Append('|');
            bool first = true;
            void Add(string key, string value, int max)
            {
                if (string.IsNullOrEmpty(value))
                {
                    return;
                }

                string text = Clean(value, Math.Min(limit, max)).Replace("\\", "\\\\").Replace("=", "\\=").Replace("\r\n", "\\n").Replace("\n", "\\n").Replace("\r", "\\n");
                line.Append(first ? "" : " ").Append(key).Append('=').Append(text);
                first = false;
            }

            void AddCustom(int number, string label, string value)
            {
                if (!string.IsNullOrEmpty(value))
                {
                    Add($"cs{number}Label", label, 100);
                    Add($"cs{number}", value, 4000);
                }
            }

            Add("rt", new DateTimeOffset(r.TimestampUtc).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), 20);
            Add("dvchost", host, 100);
            Add("cat", r.Log, 100);
            if (IPAddress.TryParse(r.SourceIp, out IPAddress ip) && ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                Add("c6a2Label", "Source IPv6 Address", 100); // src takes IPv4 only
                Add("c6a2", r.SourceIp, 100);
            }
            else if (ip != null)
            {
                Add("src", r.SourceIp, 100);
            }

            Add("suser", r.UserName, 1023);
            Add("suid", r.UserId?.ToString(), 1023);
            Add("outcome", r.Outcome?.ToLowerInvariant(), 63);
            AddCustom(1, "channel", r.Channel);
            AddCustom(2, "targetType", r.TargetType);
            AddCustom(3, "targetId", r.TargetId);
            AddCustom(4, "targetName", r.TargetName);
            AddCustom(5, "details", DetailsText(r));
            AddCustom(6, r.Exception != null ? "exception" : "logger", r.Exception ?? r.Logger);
            Add("msg", r.Message, 1023);
            return line.ToString();
        }

        private string Leef(FileLogRecord r, int limit)
        {
            var line = new StringBuilder("LEEF:2.0");
            foreach (string part in new[] { Vendor, Product, version, r.Action })
            {
                line.Append('|').Append(OneLine(part, 255).Replace('|', '/'));
            }

            line.Append("|x09|");
            bool first = true;
            void Add(string key, string value)
            {
                if (!string.IsNullOrEmpty(value))
                {
                    // LEEF has no escape character: the delimiter and line breaks become spaces.
                    line.Append(first ? "" : "\t").Append(key).Append('=').Append(OneLine(value, limit));
                    first = false;
                }
            }

            Add("devTime", new DateTimeOffset(r.TimestampUtc).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
            Add("cat", r.Log);
            Add("sev", Sev(r.Severity, 1).ToString(CultureInfo.InvariantCulture));
            Add("src", IPAddress.TryParse(r.SourceIp, out _) ? r.SourceIp : null);
            Add("usrName", r.UserName);
            Add("userId", r.UserId?.ToString());
            Add("hostName", host);
            Add("outcome", r.Outcome?.ToLowerInvariant());
            Add("channel", r.Channel);
            Add("targetType", r.TargetType);
            Add("targetId", r.TargetId);
            Add("targetName", r.TargetName);
            Add("logger", r.Logger);
            foreach (var detail in r.Details)
            {
                Add("detail_" + detail.Key, Text(detail.Value));
            }

            Add("msg", r.Message);
            Add("exception", r.Exception);
            return line.ToString();
        }

        /// <summary>CEF name: short and without personal data, as consoles group events by it.</summary>
        private static string HeaderName(FileLogRecord r) => r.Outcome == null ? r.Action : $"{r.Action} {r.Outcome.ToLowerInvariant()}";

        private static string DetailsText(FileLogRecord r) =>
            string.Join("; ", r.Details.Where(d => d.Value != null).Select(d => $"{d.Key}: {Text(d.Value)}"));

        private static string SeverityName(FileLogSeverity severity) => severity.ToString().ToLowerInvariant();

        private static int Sev(FileLogSeverity severity, int debug) => severity switch
        {
            FileLogSeverity.Critical => 10,
            FileLogSeverity.Error => 8,
            FileLogSeverity.Warning => 6,
            FileLogSeverity.Information => 3,
            _ => debug,
        };

        private static void WriteObject(Utf8JsonWriter writer, string name, int limit, params (string Key, object Value)[] fields)
        {
            if (fields.All(f => IsEmpty(f.Value)))
            {
                return;
            }

            writer.WriteStartObject(name);
            foreach (var (key, value) in fields)
            {
                WriteValue(writer, key, value, limit);
            }

            writer.WriteEndObject();
        }

        private static bool IsEmpty(object value) => value is null or "";

        private static void WriteValue(Utf8JsonWriter writer, string name, object value, int limit)
        {
            switch (value)
            {
                case null or "":
                    break;
                case bool flag:
                    writer.WriteBoolean(name, flag);
                    break;
                case int or long:
                    writer.WriteNumber(name, Convert.ToInt64(value, CultureInfo.InvariantCulture));
                    break;
                case double number when double.IsFinite(number):
                    writer.WriteNumber(name, number);
                    break;
                default:
                    writer.WriteString(name, Clean(Text(value), limit));
                    break;
            }
        }

        private static string Text(object value) => value switch
        {
            null => null,
            bool flag => flag ? "true" : "false",
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        };

        private static string OneLine(string value, int limit) =>
            new(Clean(value ?? string.Empty, limit).Select(c => char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c).ToArray());

        /// <summary>Removes control characters (a zero byte makes a Wazuh agent drop the line), keeps tabs and line breaks, and shortens.</summary>
        private static string Clean(string value, int limit)
        {
            bool cut = value.Length > limit;
            if (cut)
            {
                value = value[..(char.IsHighSurrogate(value[limit - 1]) ? limit - 1 : limit)];
            }

            if (value.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n')))
            {
                value = new string(value.Select(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n') ? ' ' : c).ToArray());
            }

            return cut ? value + "…" : value;
        }
    }

    /// <summary>Elastic Common Schema: <c>event.category</c> and a <c>event.type</c> that the schema allows for it.</summary>
    internal static class EcsClassification
    {
        public static (string Category, string Type) Of(FileLogRecord r)
        {
            switch (r.Log)
            {
                case FileLogNames.Read: return ("email", "info");
                case FileLogNames.SmtpSession: return ("network", "connection");
                case FileLogNames.Csp: return ("web", "info");
                case FileLogNames.Server: return (null, null);
            }

            string action = r.Action ?? string.Empty;
            if (action.StartsWith("auth.", StringComparison.Ordinal) && !action.Contains("settings") && !action.Contains("tenant")
                || action.StartsWith("passkey.login", StringComparison.Ordinal))
            {
                return ("authentication", action.EndsWith(".logout", StringComparison.Ordinal) ? "end" : action.Contains(".login") ? "start" : "info");
            }

            if (action.StartsWith("message.", StringComparison.Ordinal) || action.StartsWith("export.", StringComparison.Ordinal))
            {
                return ("email", "info");
            }

            string change = action.EndsWith("created", StringComparison.Ordinal) || action.EndsWith("registered", StringComparison.Ordinal) ? "creation"
                : action.EndsWith("deleted", StringComparison.Ordinal) || action.EndsWith("removed", StringComparison.Ordinal) || action.EndsWith("revoked", StringComparison.Ordinal) ? "deletion"
                : action.EndsWith("exported", StringComparison.Ordinal) || action.EndsWith("denied", StringComparison.Ordinal) ? "info" : "change";
            bool iam = new[] { "user", "user_group", "acl", "acl_object", "api_token", "passkey" }.Contains(action.Split('.')[0]);
            return (iam ? "iam" : "configuration", change);
        }
    }
}
