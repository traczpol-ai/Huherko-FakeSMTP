using System;
using System.Collections.Generic;
using System.Linq;

namespace Huherko.FakeSmtp.Server.Export
{
    public enum ExportColumnType
    {
        Text,
        DateTime,
        Bytes,
        Integer,
    }

    public sealed class ExportColumn
    {
        public ExportColumn(string key, string label, ExportColumnType type, bool isDefault, bool needsMime = false, bool isBody = false)
        {
            Key = key;
            Label = label;
            Type = type;
            IsDefault = isDefault;
            NeedsMime = needsMime;
            IsBody = isBody;
        }

        public string Key { get; }

        public string Label { get; }

        public ExportColumnType Type { get; }

        public bool IsDefault { get; }

        /// <summary>Wartość wymaga sparsowania MIME wiadomości.</summary>
        public bool NeedsMime { get; }

        public bool IsBody { get; }
    }

    /// <summary>Słownik kolumn wspólny dla CSV i XLSX (ADR-064). Pola niedostępne w wiadomości zostają puste.</summary>
    public static class ExportColumns
    {
        public static readonly IReadOnlyList<ExportColumn> All = new[]
        {
            new ExportColumn("id", "Message ID", ExportColumnType.Text, false),
            new ExportColumn("messageId", "Message-ID header", ExportColumnType.Text, true, needsMime: true),
            new ExportColumn("from", "From", ExportColumnType.Text, true, needsMime: true),
            new ExportColumn("fromEmail", "From (e-mail)", ExportColumnType.Text, false, needsMime: true),
            new ExportColumn("to", "To", ExportColumnType.Text, true, needsMime: true),
            new ExportColumn("toEmails", "To (e-mails)", ExportColumnType.Text, false, needsMime: true),
            new ExportColumn("cc", "Cc", ExportColumnType.Text, true, needsMime: true),
            new ExportColumn("bcc", "Bcc (envelope only)", ExportColumnType.Text, false),
            new ExportColumn("subject", "Subject", ExportColumnType.Text, true),
            new ExportColumn("sentDate", "Sent", ExportColumnType.DateTime, true, needsMime: true),
            new ExportColumn("receivedDate", "Received", ExportColumnType.DateTime, true),
            new ExportColumn("size", "Size", ExportColumnType.Bytes, true),
            new ExportColumn("folder", "Folder", ExportColumnType.Text, true),
            new ExportColumn("isRead", "Read", ExportColumnType.Text, true),
            new ExportColumn("isFlagged", "Flagged", ExportColumnType.Text, false),
            new ExportColumn("categories", "Categories", ExportColumnType.Text, false),
            new ExportColumn("attachmentCount", "Attachments", ExportColumnType.Integer, true),
            new ExportColumn("attachmentNames", "Attachment names", ExportColumnType.Text, false, needsMime: true),
            new ExportColumn("attachmentSizes", "Attachment sizes", ExportColumnType.Text, false, needsMime: true),
            new ExportColumn("attachmentTypes", "Attachment MIME types", ExportColumnType.Text, false, needsMime: true),
            new ExportColumn("senderIp", "Sender IP", ExportColumnType.Text, false),
            new ExportColumn("senderDomain", "Sender domain", ExportColumnType.Text, false),
            new ExportColumn("recipientDomains", "Recipient domains", ExportColumnType.Text, false, needsMime: true),
            new ExportColumn("relayed", "Relayed", ExportColumnType.Text, false),
            new ExportColumn("relayTo", "Relayed to", ExportColumnType.Text, false),
            new ExportColumn("relayDate", "Relay date", ExportColumnType.DateTime, false),
            new ExportColumn("relayError", "Relay error", ExportColumnType.Text, false),
            new ExportColumn("bodyText", "Text body", ExportColumnType.Text, false, needsMime: true, isBody: true),
            new ExportColumn("bodyHtml", "HTML body", ExportColumnType.Text, false, needsMime: true, isBody: true),
        };

        private static readonly Dictionary<string, ExportColumn> ByKey = All.ToDictionary(c => c.Key, StringComparer.Ordinal);

        public static IReadOnlyList<ExportColumn> Defaults => All.Where(c => c.IsDefault).ToArray();

        public static bool TryResolve(IEnumerable<string> keys, out List<ExportColumn> columns, out string error)
        {
            columns = new List<ExportColumn>();
            error = null;
            if (keys == null || !keys.Any())
            {
                columns.AddRange(Defaults);
                return true;
            }

            foreach (string key in keys)
            {
                if (key == null || !ByKey.TryGetValue(key, out ExportColumn column))
                {
                    error = "Unknown column '" + (key ?? string.Empty) + "'.";
                    return false;
                }

                if (columns.Any(c => c.Key == key))
                {
                    error = "Column '" + key + "' is selected twice.";
                    return false;
                }

                columns.Add(column);
            }

            return true;
        }
    }
}
