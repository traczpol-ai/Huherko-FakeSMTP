using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.FileLog;
using Huherko.FakeSmtp.Server.Settings;
using Xunit;

namespace Huherko.FakeSmtp.Tests.FileLog
{
    /// <summary>ADR-093: one line per event in each format, as the systems that read them expect it.</summary>
    public class FileLogFormatterTests
    {
        private static readonly DateTime Time = new(2026, 12, 23, 7, 28, 10, 123, DateTimeKind.Utc);
        private readonly FileLogFormatter formatter = new("srv1", "1.0.28");

        public static TheoryData<FileLogFormat> Formats => new(Enum.GetValues<FileLogFormat>());

        private static FileLogRecord Audit(string actor = "jan|=\\", string ip = "10.0.0.5", string details = "{\"reason\":\"bad\",\"attempt\":3,\"known\":true,\"changedFields\":[\"A\",\"B\"]}") =>
            FileLogRecord.FromAudit(new AuditEvent
            {
                Timestamp = Time, Action = AuditActions.LoginFailed, Outcome = "Failure", ActorName = actor, Channel = "Web", SourceIp = ip,
                TargetType = "User", TargetId = "42", TargetName = "Żółw", DetailsJson = details,
            });

        private string Line(FileLogRecord record, FileLogFormat format)
        {
            string line = new UTF8Encoding(false, true).GetString(formatter.Format(record, format));
            line.Should().EndWith("\n");
            line = line[..^1];
            line.Should().NotContainAny("\n", "\r");
            return line;
        }

        private JsonElement Json(FileLogRecord record, FileLogFormat format) => JsonDocument.Parse(Line(record, format)).RootElement;

        [Fact]
        public void Json_IsFlat_WithTheFieldsThatRulesUse()
        {
            JsonElement json = Json(Audit(), FileLogFormat.Json);

            json.GetProperty("timestamp").GetString().Should().Be("2026-12-23T07:28:10.123Z");
            json.GetProperty("product").GetString().Should().Be("huherko-fakesmtp");
            json.GetProperty("log_type").GetString().Should().Be("audit");
            json.GetProperty("event_action").GetString().Should().Be("auth.login.failed");
            json.GetProperty("outcome").GetString().Should().Be("failure");
            json.GetProperty("severity").GetString().Should().Be("warning");
            json.GetProperty("srcip").GetString().Should().Be("10.0.0.5");
            json.GetProperty("user_name").GetString().Should().Be("jan|=\\");
            json.GetProperty("target_name").GetString().Should().Be("Żółw");
            json.GetProperty("detail_attempt").GetInt32().Should().Be(3);
            json.GetProperty("detail_known").GetBoolean().Should().BeTrue();
            json.GetProperty("detail_changed_fields").GetString().Should().Be("A; B");
            json.TryGetProperty("exception", out _).Should().BeFalse("empty fields are left out");
            // Microsoft Sentinel does not take nested values; Wazuh rules cannot use its fixed names as custom fields; Splunk has its own host and source.
            json.EnumerateObject().Should().OnlyContain(p => p.Value.ValueKind != JsonValueKind.Object && p.Value.ValueKind != JsonValueKind.Array);
            json.EnumerateObject().Select(p => p.Name).Should().NotContain(new[] { "action", "id", "status", "url", "user", "protocol", "data", "host", "source" })
                .And.OnlyContain(n => Regex.IsMatch(n, "^[a-z][a-z0-9_]{0,44}$")).And.OnlyHaveUniqueItems();
        }

        [Fact]
        public void Ecs_UsesTheSchemaNamesAndAllowedValues()
        {
            JsonElement json = Json(Audit(), FileLogFormat.Ecs);

            json.GetProperty("@timestamp").GetString().Should().Be("2026-12-23T07:28:10.123Z");
            json.GetProperty("ecs").GetProperty("version").GetString().Should().NotBeEmpty();
            JsonElement ev = json.GetProperty("event");
            ev.GetProperty("kind").GetString().Should().Be("event");
            ev.GetProperty("dataset").GetString().Should().Be("fakesmtp.audit");
            ev.GetProperty("outcome").GetString().Should().Be("failure");
            ev.GetProperty("category")[0].GetString().Should().Be("authentication");
            ev.GetProperty("type")[0].GetString().Should().Be("start");
            json.GetProperty("source").GetProperty("ip").GetString().Should().Be("10.0.0.5");
            json.GetProperty("user").GetProperty("name").GetString().Should().Be("jan|=\\");
            json.GetProperty("labels").EnumerateObject().Should().OnlyContain(p => p.Value.ValueKind == JsonValueKind.String);
            json.GetProperty("labels").GetProperty("attempt").GetString().Should().Be("3");
        }

        [Fact]
        public void Ecs_EveryAuditAction_HasACategoryAndATypeAllowedForIt()
        {
            var allowed = new Dictionary<string, string[]>
            {
                ["authentication"] = ["start", "end", "info"],
                ["iam"] = ["admin", "change", "creation", "deletion", "group", "info", "user"],
                ["configuration"] = ["access", "change", "creation", "deletion", "info"],
                ["email"] = ["info"],
            };
            foreach (string action in AuditActions.All)
            {
                var row = new AuditEvent { Timestamp = Time, Action = action, Outcome = "Denied" };
                JsonElement ev = Json(FileLogRecord.FromAudit(row), FileLogFormat.Ecs).GetProperty("event");
                allowed.Should().ContainKey(ev.GetProperty("category")[0].GetString(), action)
                    .WhoseValue.Should().Contain(ev.GetProperty("type")[0].GetString(), action);
                ev.GetProperty("outcome").GetString().Should().Be("failure");
            }
        }

        [Fact]
        public void Ecs_AnAddressThatIsNotAnIp_IsLeftOut_BecauseElasticWouldRefuseTheEvent()
        {
            Json(Audit(ip: "unknown"), FileLogFormat.Ecs).TryGetProperty("source", out _).Should().BeFalse();
        }

        [Fact]
        public void Gelf_HasTheMandatoryFields_AndOnlyTextsAndNumbers()
        {
            JsonElement json = Json(Audit(), FileLogFormat.Gelf);

            json.GetProperty("version").GetString().Should().Be("1.1");
            json.GetProperty("host").GetString().Should().Be("srv1");
            json.GetProperty("short_message").GetString().Should().NotBeEmpty();
            json.GetProperty("timestamp").GetRawText().Should().Be("1798010890.123");
            json.GetProperty("level").GetInt32().Should().Be(4);
            json.GetProperty("_detail_known").GetString().Should().Be("true");
            json.EnumerateObject().Should().OnlyContain(p => p.Value.ValueKind == JsonValueKind.String || p.Value.ValueKind == JsonValueKind.Number);
            json.TryGetProperty("_id", out _).Should().BeFalse();
            foreach (var p in json.EnumerateObject().Where(p => p.Name.StartsWith('_')))
            {
                p.Name.Should().MatchRegex(@"^[\w\.\-]*$");
            }
        }

        [Fact]
        public void Gelf_AnEmptyMessage_GetsTheActionInstead()
        {
            var record = new FileLogRecord { TimestampUtc = Time, Log = "server", Action = "server.log", Message = " " };
            Json(record, FileLogFormat.Gelf).GetProperty("short_message").GetString().Should().Be("server.log");
        }

        [Fact]
        public void Cef_HasTheHeader_AndEscapesTheExtension()
        {
            string line = Line(Audit(), FileLogFormat.Cef);

            line.Should().StartWith("CEF:0|Huherko|FakeSMTP|1.0.28|auth.login.failed|auth.login.failed failure|6|rt=1798010890123 ");
            line.Should().Contain(" src=10.0.0.5 ").And.Contain(@" suser=jan|\=\\ ").And.Contain(" outcome=failure ")
                .And.Contain("cs4Label=targetName cs4=Żółw").And.Contain("cs5=reason: bad; attempt: 3; known: true; changed_fields: A; B");
        }

        [Fact]
        public void Cef_IPv6_HasItsOwnField()
        {
            Line(Audit(ip: "2001:db8::1"), FileLogFormat.Cef).Should().Contain("c6a2Label=Source IPv6 Address c6a2=2001:db8::1").And.NotContain(" src=");
        }

        [Fact]
        public void Leef_IsSeparatedByTabs_AndSeverityIsInRange()
        {
            string line = Line(Audit(actor: "a\tb"), FileLogFormat.Leef);

            line.Should().StartWith("LEEF:2.0|Huherko|FakeSMTP|1.0.28|auth.login.failed|x09|devTime=1798010890123\tcat=audit\tsev=6\tsrc=10.0.0.5\t");
            string[] fields = line.Split('|', 7)[6].Split('\t');
            fields.Should().OnlyContain(f => f.Contains('=')).And.Contain("usrName=a b").And.Contain("detail_changed_fields=A; B");
            foreach (FileLogSeverity severity in Enum.GetValues<FileLogSeverity>())
            {
                string one = Line(new FileLogRecord { TimestampUtc = Time, Log = "server", Action = "server.log", Severity = severity }, FileLogFormat.Leef);
                int.Parse(Regex.Match(one, @"\tsev=(\d+)").Groups[1].Value).Should().BeInRange(1, 10);
            }
        }

        [Theory]
        [MemberData(nameof(Formats))]
        public void TextFromOutside_CannotStartANewEvent(FileLogFormat format)
        {
            const string forged = "x\r\n{\"event_action\":\"forged\"}\nCEF:0|a\u2028b\u0085c\0d\u001b[31m";
            string line = Line(new FileLogRecord { TimestampUtc = Time, Log = "server", Action = "server.log", Message = forged, UserName = forged, Exception = forged }, format);
            line.Should().NotContainAny("\0", "\u001b", "\\u0000");
        }

        [Theory]
        [MemberData(nameof(Formats))]
        public void AVeryLongEvent_StaysWithinTheLimitOfAWazuhAgent_AndIsValid(FileLogFormat format)
        {
            string text = string.Concat(Enumerable.Repeat("ż\"\\\n😀", 20_000));
            var record = new FileLogRecord
            {
                TimestampUtc = Time, Log = "server", Action = "server.log", Message = text, Exception = text, UserName = text, TargetName = text,
                Details = Enumerable.Range(0, 20).Select(i => new KeyValuePair<string, object>("d" + i, text)).ToList(),
            };
            byte[] line = formatter.Format(record, format);
            line.Length.Should().BeLessThanOrEqualTo(FileLogFormatter.MaxLineBytes);
            new UTF8Encoding(false, true).GetString(line).Should().NotContain("\uFFFD");
            if (format is FileLogFormat.Json or FileLogFormat.Ecs or FileLogFormat.Gelf)
            {
                Json(record, format).ValueKind.Should().Be(JsonValueKind.Object);
            }
        }

        [Fact]
        public void ReadLog_HasTheMetadataOfTheMessage()
        {
            JsonElement json = Json(FileLogRecord.FromRead(new MessageReadEvent
            {
                Timestamp = Time, Kind = "view", ActorName = "jan", MessageCount = 1, AdminOnly = true, Mailbox = "Default", Folder = "INBOX",
                Subject = "Invoice", FromAddress = "a@b.pl", ReceivedDate = Time, MessageId = "m1", DetailsJson = "{\"to\":\"c@d.pl\"}",
            }), FileLogFormat.Json);

            json.GetProperty("log_type").GetString().Should().Be("read");
            json.GetProperty("event_action").GetString().Should().Be("message.read.view");
            json.GetProperty("target_name").GetString().Should().Be("Invoice");
            json.GetProperty("detail_admin_only").GetBoolean().Should().BeTrue();
            json.GetProperty("detail_to").GetString().Should().Be("c@d.pl");
            json.GetProperty("detail_received_date").GetString().Should().Be("2026-12-23T07:28:10.123Z");
        }

        [Fact]
        public void Extensions_AreDifferent_AndThePatternOfTheFirstFormatMatchesOnlyItself()
        {
            var names = Enum.GetValues<FileLogFormat>().Select(FileLogFormatter.Extension).ToList();
            names.Should().OnlyHaveUniqueItems();
            names.Where(n => n.EndsWith("json") && !n.EndsWith("ndjson")).Should().Equal("json");
        }
    }
}
