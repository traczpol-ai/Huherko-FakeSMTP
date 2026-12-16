using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MimeKit;

namespace Huherko.FakeSmtp.Server.Transfer
{
    /// <summary>Plik .msg jest niepoprawny albo nie da się go przekonwertować.</summary>
    public sealed class MsgFormatException : Exception
    {
        public MsgFormatException(string message, Exception inner = null) : base(message, inner)
        {
        }
    }

    /// <summary>
    /// ADR-061: konwersja między wiadomością MIME (.eml, tak jak jest przechowywana) a Outlook .msg.
    /// Odczyt .msg robi MsgReader, zapis MsgKit (obie biblioteki na licencji MIT). Zgodność wygenerowanych plików
    /// z Outlookiem nie została sprawdzona w samym Outlooku, tylko odczytem z powrotem tą samą biblioteką.
    /// </summary>
    public static class MsgConverter
    {
        private static readonly byte[] OleSignature = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };

        private const int MaxNestingDepth = 3;

        /// <summary>Nagłówki ustawiane z właściwości .msg albo opisujące MIME; z nagłówków transportowych nie są kopiowane.</summary>
        private static readonly HashSet<string> OwnHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "From", "To", "Cc", "Bcc", "Subject", "Date", "MIME-Version", "Sender", "Message-ID",
        };

        public static bool IsMsg(ReadOnlySpan<byte> data) =>
            data.Length >= OleSignature.Length && data[..OleSignature.Length].SequenceEqual(OleSignature);

        /// <summary>Przekształca plik .msg w wiadomość MIME.</summary>
        public static MimeMessage ToMime(byte[] msgData) => ToMime(msgData, 0);

        private static MimeMessage ToMime(byte[] msgData, int depth)
        {
            if (msgData == null || !IsMsg(msgData))
            {
                throw new MsgFormatException("The file is not a valid Outlook .msg file.");
            }

            try
            {
                using var stream = new MemoryStream(msgData, writable: false);
                using var msg = new MsgReader.Outlook.Storage.Message(stream, FileAccess.Read, false);
                return Build(msg, depth);
            }
            catch (MsgFormatException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw new MsgFormatException("The .msg file could not be read: " + ex.Message, ex);
            }
        }

        private static MimeMessage Build(MsgReader.Outlook.Storage.Message msg, int depth)
        {
            var mime = new MimeMessage();

            string senderEmail = Clean(msg.Sender?.Email);
            string senderName = Clean(msg.Sender?.DisplayName);
            if (string.IsNullOrWhiteSpace(senderEmail) || !senderEmail.Contains('@'))
            {
                senderEmail = Clean(msg.SenderRepresenting?.Email);
                senderName = string.IsNullOrWhiteSpace(senderName) ? Clean(msg.SenderRepresenting?.DisplayName) : senderName;
            }

            mime.From.Add(MakeAddress(senderName, senderEmail, "unknown@localhost"));

            foreach (var recipient in msg.Recipients ?? new List<MsgReader.Outlook.Storage.Recipient>())
            {
                var address = MakeAddress(Clean(recipient.DisplayName), Clean(recipient.Email), null);
                if (address == null)
                {
                    continue;
                }

                if (recipient.Type == MsgReader.Outlook.RecipientType.Cc)
                {
                    mime.Cc.Add(address);
                }
                else if (recipient.Type == MsgReader.Outlook.RecipientType.Bcc)
                {
                    mime.Bcc.Add(address);
                }
                else
                {
                    mime.To.Add(address);
                }
            }

            mime.Subject = msg.Subject ?? string.Empty;
            DateTimeOffset? sent = msg.SentOn;
            mime.Date = sent ?? DateTimeOffset.UtcNow;

            var builder = new BodyBuilder
            {
                TextBody = msg.BodyText,
                HtmlBody = msg.BodyHtml,
            };

            int attachmentCount = 0;
            foreach (object item in msg.Attachments ?? new List<object>())
            {
                if (++attachmentCount > 500)
                {
                    throw new MsgFormatException("The .msg file has too many attachments.");
                }

                if (item is MsgReader.Outlook.Storage.Attachment attachment)
                {
                    byte[] data = attachment.Data ?? Array.Empty<byte>();
                    string fileName = string.IsNullOrWhiteSpace(attachment.FileName) ? "attachment" : attachment.FileName;
                    ContentType type = ContentType.TryParse(attachment.MimeType ?? string.Empty, out ContentType parsed) ? parsed : new ContentType("application", "octet-stream");
                    if (attachment.IsInline && !string.IsNullOrWhiteSpace(attachment.ContentId))
                    {
                        MimeEntity linked = builder.LinkedResources.Add(fileName, data, type);
                        linked.ContentId = attachment.ContentId.Trim('<', '>');
                    }
                    else
                    {
                        builder.Attachments.Add(fileName, data, type);
                    }
                }
                else if (item is MsgReader.Outlook.Storage.Message nested && depth < MaxNestingDepth)
                {
                    using var embedded = new MemoryStream();
                    Build(nested, depth + 1).WriteTo(embedded);
                    string name = (string.IsNullOrWhiteSpace(nested.Subject) ? "message" : SafeFileName(nested.Subject)) + ".eml";
                    builder.Attachments.Add(name, embedded.ToArray(), new ContentType("message", "rfc822"));
                }
            }

            mime.Body = builder.ToMessageBody();
            CopyTransportHeaders(mime, msg.TransportMessageHeaders?.ToString());
            if (string.IsNullOrEmpty(mime.MessageId))
            {
                mime.MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId();
            }

            return mime;
        }

        /// <summary>Zachowuje pozostałe nagłówki z oryginalnych nagłówków transportowych (Received, Message-ID, X-*, Reply-To i inne).</summary>
        private static void CopyTransportHeaders(MimeMessage mime, string transportHeaders)
        {
            if (string.IsNullOrWhiteSpace(transportHeaders))
            {
                return;
            }

            try
            {
                string normalized = transportHeaders.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n') + "\n\n";
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(normalized));
                HeaderList original = HeaderList.Load(stream);
                foreach (Header header in original)
                {
                    string field = header.Field;
                    if (string.Equals(field, "Message-ID", StringComparison.OrdinalIgnoreCase))
                    {
                        string id = header.Value?.Trim().Trim('<', '>');
                        if (!string.IsNullOrEmpty(id) && string.IsNullOrEmpty(mime.MessageId))
                        {
                            mime.MessageId = id;
                        }

                        continue;
                    }

                    if (OwnHeaders.Contains(field) || field.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    mime.Headers.Add(field, header.Value ?? string.Empty);
                }
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or IOException)
            {
                // Nagłówki transportowe są dodatkiem; uszkodzone nie przerywają importu.
            }
        }

        /// <summary>Przekształca wiadomość MIME (zawartość pliku .eml) w plik Outlook .msg.</summary>
        public static byte[] FromMime(MimeMessage mime)
        {
            ArgumentNullException.ThrowIfNull(mime);

            MailboxAddress from = mime.From.Mailboxes.FirstOrDefault();
            var sender = new MsgKit.Sender(from?.Address ?? "unknown@localhost", from?.Name ?? string.Empty);
            using var email = new MsgKit.Email(sender, mime.Subject ?? string.Empty);

            foreach (MailboxAddress to in mime.To.Mailboxes)
            {
                email.Recipients.AddTo(to.Address, to.Name ?? string.Empty);
            }

            foreach (MailboxAddress cc in mime.Cc.Mailboxes)
            {
                email.Recipients.AddCc(cc.Address, cc.Name ?? string.Empty);
            }

            foreach (MailboxAddress bcc in mime.Bcc.Mailboxes)
            {
                email.Recipients.AddBcc(bcc.Address, bcc.Name ?? string.Empty);
            }

            email.BodyText = mime.TextBody ?? string.Empty;
            string html = mime.HtmlBody;
            if (!string.IsNullOrEmpty(html))
            {
                email.BodyHtml = html;
            }

            email.SentOn = mime.Date == DateTimeOffset.MinValue ? DateTime.UtcNow : mime.Date.UtcDateTime;
            if (!string.IsNullOrEmpty(mime.MessageId))
            {
                email.InternetMessageId = "<" + mime.MessageId + ">";
            }

            email.TransportMessageHeadersText = string.Join("\r\n", mime.Headers.Select(h => h.Field + ": " + (h.Value ?? string.Empty).Replace("\r", " ").Replace("\n", " "))) + "\r\n";

            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (MimeEntity entity in mime.BodyParts)
            {
                bool attachment = entity.ContentDisposition?.Disposition == ContentDisposition.Attachment;
                bool inline = !attachment && !string.IsNullOrEmpty(entity.ContentId) && entity is MimePart && !(entity is TextPart);
                if (!attachment && !inline)
                {
                    continue;
                }

                byte[] data;
                string name;
                if (entity is MimePart part)
                {
                    using var buffer = new MemoryStream();
                    part.Content?.DecodeTo(buffer);
                    data = buffer.ToArray();
                    name = part.FileName ?? part.ContentType.Name ?? "attachment";
                }
                else if (entity is MessagePart messagePart)
                {
                    using var buffer = new MemoryStream();
                    messagePart.Message?.WriteTo(buffer);
                    data = buffer.ToArray();
                    name = SafeFileName(messagePart.Message?.Subject ?? "message") + ".eml";
                }
                else
                {
                    continue;
                }

                name = UniqueName(SafeFileName(name), usedNames);
                // Strumień zamyka dopiero Email.Dispose po zapisie, więc nie może być tu w using.
                var content = new MemoryStream(data);
                if (inline)
                {
                    email.Attachments.Add(content, name, -1, true, entity.ContentId);
                }
                else
                {
                    email.Attachments.Add(content, name);
                }
            }

            using var output = new MemoryStream();
            email.Save(output);
            return output.ToArray();
        }

        private static string UniqueName(string name, ISet<string> used)
        {
            string candidate = name;
            string stem = Path.GetFileNameWithoutExtension(name);
            string extension = Path.GetExtension(name);
            for (int i = 2; !used.Add(candidate); i++)
            {
                candidate = $"{stem} ({i}){extension}";
            }

            return candidate;
        }

        /// <summary>Nazwa pliku bez znaków niedozwolonych w systemach plików, ograniczona długością.</summary>
        public static string SafeFileName(string name)
        {
            string value = string.IsNullOrWhiteSpace(name) ? "message" : name.Trim();
            // Platform independent: the archive is opened on Windows too, where ':' (alternate data streams), quotes and wildcards are not allowed.
            var invalid = Path.GetInvalidFileNameChars().Concat("<>:\"/\\|?*").ToArray();
            var chars = value.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray();
            string cleaned = new string(chars).Trim('.', ' ');
            if (cleaned.Length == 0)
            {
                cleaned = "message";
            }

            return cleaned.Length > 100 ? cleaned[..100] : cleaned;
        }

        private static string Clean(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static MailboxAddress MakeAddress(string name, string email, string fallback)
        {
            string address = email;
            if (string.IsNullOrWhiteSpace(address) || !address.Contains('@'))
            {
                address = fallback;
            }

            if (address == null)
            {
                return null;
            }

            try
            {
                return new MailboxAddress(name ?? string.Empty, address);
            }
            catch (ParseException)
            {
                return fallback == null ? null : new MailboxAddress(name ?? string.Empty, fallback);
            }
        }
    }
}
