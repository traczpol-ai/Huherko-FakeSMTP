using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Export.Pst;
using MimeKit;

namespace Huherko.FakeSmtp.Server.Export
{
    /// <summary>Converts a stored message into the data written to a PST.</summary>
    internal static class PstMessageMapper
    {
        public const long MaxAttachmentBytes = 200L * 1024 * 1024;
        private const int MaxHeaderCharacters = 100_000;
        private static readonly IReadOnlyList<ExportColumn> BccColumn = ResolveBcc();

        private static IReadOnlyList<ExportColumn> ResolveBcc()
        {
            ExportColumns.TryResolve(new[] { "bcc" }, out List<ExportColumn> columns, out _);
            return columns;
        }

        private static List<(string Name, string Email)> People(InternetAddressList list) =>
            list == null ? new List<(string, string)>() : list.Mailboxes.Select(m => (m.Name ?? string.Empty, m.Address ?? string.Empty)).ToList();

        public static PstMessageData Map(ExportMessageData data, AccessPrincipal principal, Action<string> note)
        {
            Huherko.FakeSmtp.DbModel.Message m = data.Message;
            MimeMessage mime = ExportRowBuilder.ParseMime(m);
            var bcc = new List<(string, string)>();
            if (ExportRowBuilder.Build(BccColumn, data, principal)[0] is string joined)
            {
                bcc.AddRange(joined.Split(new[] { "; " }, StringSplitOptions.RemoveEmptyEntries).Select(a => (string.Empty, a)));
            }

            MailboxAddress from = mime?.From.Mailboxes.FirstOrDefault();
            DateTime? sent = mime != null && mime.Date != DateTimeOffset.MinValue ? mime.Date.UtcDateTime : null;
            string headers = null;
            if (mime != null)
            {
                headers = string.Join("\r\n", mime.Headers.Select(h => h.Field + ": " + h.Value));
                if (headers.Length > MaxHeaderCharacters)
                {
                    headers = headers.Substring(0, MaxHeaderCharacters);
                }
            }

            return new PstMessageData
            {
                Subject = m.Subject,
                BodyText = mime?.TextBody,
                BodyHtml = mime?.HtmlBody,
                SenderName = from?.Name,
                SenderEmail = from?.Address ?? m.HeaderFrom,
                To = People(mime?.To),
                Cc = People(mime?.Cc),
                Bcc = bcc,
                Sent = sent,
                Received = DateTime.SpecifyKind(m.ReceivedDate, DateTimeKind.Utc),
                IsRead = data.IsRead,
                IsFlagged = data.IsFlagged,
                TransportHeaders = headers,
                MessageId = mime?.MessageId ?? m.MessageIdHeader,
                Size = m.Data?.Length ?? 0,
                Attachments = Attachments(mime, note),
            };
        }

        private static List<PstAttachment> Attachments(MimeMessage mime, Action<string> note)
        {
            var result = new List<PstAttachment>();
            if (mime == null)
            {
                return result;
            }

            var seen = new HashSet<MimeEntity>();
            IEnumerable<MimeEntity> candidates = mime.Attachments.Concat(mime.BodyParts.OfType<MimePart>().Where(p => !string.IsNullOrEmpty(p.ContentId) && !p.ContentType.IsMimeType("text", "*")));
            foreach (MimeEntity entity in candidates)
            {
                if (!seen.Add(entity))
                {
                    continue;
                }

                if (result.Count >= PstMessageData.MaxAttachments)
                {
                    note("A message has more than " + PstMessageData.MaxAttachments + " attachments; the extra ones were left out of the PST.");
                    break;
                }

                try
                {
                    using var buffer = new MemoryStream();
                    string name;
                    string type;
                    string contentId = (entity as MimePart)?.ContentId;
                    if (entity is MimePart part)
                    {
                        if (part.Content == null)
                        {
                            continue;
                        }

                        part.Content.DecodeTo(buffer);
                        name = part.FileName ?? part.ContentType?.Name ?? "attachment";
                        type = part.ContentType?.MimeType ?? "application/octet-stream";
                    }
                    else if (entity is MessagePart messagePart && messagePart.Message != null)
                    {
                        messagePart.Message.WriteTo(buffer);
                        name = (messagePart.ContentDisposition?.FileName ?? messagePart.Message.Subject ?? "message") + ".eml";
                        type = "message/rfc822";
                    }
                    else
                    {
                        continue;
                    }

                    if (buffer.Length > MaxAttachmentBytes)
                    {
                        note("An attachment larger than " + (MaxAttachmentBytes / 1024 / 1024) + " MB was left out of the PST.");
                        continue;
                    }

                    result.Add(new PstAttachment { Name = name, Data = buffer.ToArray(), MimeType = type, ContentId = contentId });
                }
                catch (Exception e) when (e is FormatException || e is InvalidOperationException || e is IOException)
                {
                    note("An attachment could not be read and was left out of the PST.");
                }
            }

            return result;
        }
    }
}
