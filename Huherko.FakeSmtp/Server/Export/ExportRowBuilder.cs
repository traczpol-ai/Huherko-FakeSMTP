using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MimeKit;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;

namespace Huherko.FakeSmtp.Server.Export
{
    /// <summary>Wiadomość wraz ze stanem w widoku użytkownika, dla którego powstaje eksport.</summary>
    public sealed class ExportMessageData
    {
        public Message Message { get; init; }

        public string Folder { get; init; }

        public bool IsRead { get; init; }

        public bool IsFlagged { get; init; }

        public string Categories { get; init; }
    }

    /// <summary>Wartości kolumn z danych wiadomości. Pola niedostępne zostają puste (null); nic nie jest zmyślane.</summary>
    public static class ExportRowBuilder
    {
        private sealed class CountingStream : Stream
        {
            public long Count { get; private set; }

            public override bool CanRead => false;

            public override bool CanSeek => false;

            public override bool CanWrite => true;

            public override long Length => Count;

            public override long Position { get => Count; set => throw new NotSupportedException(); }

            public override void Flush()
            {
            }

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => Count += count;
        }

        public static MimeMessage ParseMime(Message message)
        {
            if (message?.Data == null || message.Data.Length == 0)
            {
                return null;
            }

            try
            {
                using var stream = new MemoryStream(message.Data, writable: false);
                return MimeMessage.Load(ParserOptions.Default, stream);
            }
            catch (Exception e) when (e is FormatException || e is InvalidOperationException || e is IOException)
            {
                return null;
            }
        }

        private static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

        private static string Join(IEnumerable<string> values) => string.Join("; ", values.Where(v => !string.IsNullOrEmpty(v)));

        private static IEnumerable<MailboxAddress> Mailboxes(InternetAddressList list) => list == null ? Enumerable.Empty<MailboxAddress>() : list.Mailboxes;

        private static string Address(MailboxAddress mailbox) => mailbox.Address;

        internal static IEnumerable<MimePart> Attachments(MimeMessage mime) =>
            mime == null ? Enumerable.Empty<MimePart>() : mime.Attachments.OfType<MimePart>();

        internal static string AttachmentName(MimePart part) => part.FileName ?? part.ContentType?.Name ?? string.Empty;

        internal static long DecodedSize(MimePart part)
        {
            if (part.Content == null)
            {
                return 0;
            }

            try
            {
                using var counter = new CountingStream();
                part.Content.DecodeTo(counter);
                return counter.Count;
            }
            catch (Exception e) when (e is FormatException || e is InvalidOperationException || e is IOException)
            {
                return 0;
            }
        }

        public static object[] Build(IReadOnlyList<ExportColumn> columns, ExportMessageData data, AccessPrincipal principal)
        {
            Message m = data.Message;
            MimeMessage mime = columns.Any(c => c.NeedsMime) ? ParseMime(m) : null;
            var values = new object[columns.Count];
            for (int i = 0; i < columns.Count; i++)
            {
                values[i] = Value(columns[i].Key, data, m, mime, principal);
            }

            return values;
        }

        private static object Value(string key, ExportMessageData data, Message m, MimeMessage mime, AccessPrincipal principal)
        {
            switch (key)
            {
                case "id": return m.Id.ToString();
                case "messageId": return Blank(mime?.MessageId ?? m.MessageIdHeader);
                case "from": return Blank(mime != null && mime.From.Count > 0 ? mime.From.ToString() : m.HeaderFrom);
                case "fromEmail": return Blank(mime?.From.Mailboxes.FirstOrDefault()?.Address);
                case "to": return Blank(mime?.To.ToString());
                case "toEmails": return Blank(Join(Mailboxes(mime?.To).Select(Address)));
                case "cc": return Blank(mime?.Cc.ToString());
                case "bcc":
                    if (!principal.CanViewAllRecipients || m.Recipients == null)
                    {
                        return null;
                    }

                    var visible = new HashSet<string>(Mailboxes(mime?.To).Concat(Mailboxes(mime?.Cc)).Select(a => a.Address.ToLowerInvariant()));
                    return Blank(Join(m.Recipients.Where(r => !visible.Contains((r.NormalizedAddress ?? r.Address ?? string.Empty).ToLowerInvariant())).Select(r => r.Address)));
                case "subject": return Blank(m.Subject);
                case "sentDate":
                    return mime != null && mime.Date != DateTimeOffset.MinValue ? (object)mime.Date.UtcDateTime : null;
                case "receivedDate": return AsUtc(m.ReceivedDate);
                case "size": return (long)(m.Data?.Length ?? 0);
                case "folder": return Blank(data.Folder);
                case "isRead": return data.IsRead ? "Yes" : "No";
                case "isFlagged": return data.IsFlagged ? "Yes" : "No";
                case "categories": return Blank(data.Categories);
                case "attachmentCount": return (long)m.AttachmentCount;
                case "attachmentNames": return Blank(Join(Attachments(mime).Select(AttachmentName)));
                case "attachmentSizes": return Blank(Join(Attachments(mime).Select(p => DecodedSize(p).ToString(System.Globalization.CultureInfo.InvariantCulture))));
                case "attachmentTypes": return Blank(Join(Attachments(mime).Select(p => p.ContentType?.MimeType)));
                case "senderIp": return Blank(m.ClientAddress);
                case "senderDomain": return Blank(m.HeaderFromDomain ?? m.EnvelopeFromDomain);
                case "recipientDomains":
                    return Blank(Join(Mailboxes(mime?.To).Concat(Mailboxes(mime?.Cc)).Select(a => a.Domain?.ToLowerInvariant()).Distinct()));
                case "relayed": return m.Relays != null && m.Relays.Count > 0 ? "Yes" : "No";
                case "relayTo": return m.Relays == null || m.Relays.Count == 0 ? null : Blank(Join(RecipientVisibility.Filter(m.Relays.Select(r => r.To).Distinct(), principal, m.HeaderRecipients)));
                case "relayDate": return m.Relays == null || m.Relays.Count == 0 ? null : (object)AsUtc(m.Relays.Max(r => r.SendDate));
                case "relayError": return Blank(RecipientVisibility.FilterRelayError(m.RelayError, m.Recipients?.Select(r => r.Address), principal, m.HeaderRecipients));
                case "bodyText": return Blank(mime?.TextBody);
                case "bodyHtml": return Blank(mime?.HtmlBody);
                default: return null;
            }
        }

        private static string Blank(string value) => string.IsNullOrEmpty(value) ? null : value;
    }
}
