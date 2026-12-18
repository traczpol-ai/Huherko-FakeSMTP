using Microsoft.AspNetCore.Mvc;
using MimeKit;
using Huherko.FakeSmtp.Migrations;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Huherko.FakeSmtp.ApiModel
{
    public class Message : ICacheByKey
    {
        public Message(DbModel.Message dbMessage)
        {
            Data = dbMessage.Data;
            Id = dbMessage.Id;
            From = dbMessage.From;
            To = (dbMessage.To ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Cc = Array.Empty<string>();
            Bcc = Array.Empty<string>();
            DeliveredTo = (dbMessage.DeliveredTo ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            ReceivedDate = dbMessage.ReceivedDate;
            Subject = dbMessage.Subject;
            SecureConnection = dbMessage.SecureConnection;
            SessionEncoding = dbMessage.SessionEncoding;
            EightBitTransport = dbMessage.EightBitTransport;

            Parts = new List<MessageEntitySummary>(1);
            RelayError = dbMessage.RelayError;

            // Check for bare line feed warning
            if (dbMessage.HasBareLineFeed)
            {
                Warnings.Add(new MessageWarning { Details = "Message contains bare line feeds (LF without CR). RFC 5321 requires CRLF line endings." });
            }

            if (dbMessage.MimeParseError != null)
            {
                MimeParseError = dbMessage.MimeParseError;
                Headers = new List<Header>(0);
                HasPlainTextBody = true;
            }
            else
            {
                using var stream = new MemoryStream(dbMessage.Data);
                MimeMessage = MimeMessage.Load(stream);

                if (MimeMessage.From != null)
                {
                    From = PunyCodeReplacer.DecodePunycode(MimeMessage.From.ToString());
                }

                var recipients = new List<string>(dbMessage.To.Split(",")
                    .Select(r => r.Trim())
                    .Where(r => !string.IsNullOrEmpty(r)));

                if (MimeMessage.To != null)
                {
                    To = MimeMessage.To.Select(t => PunyCodeReplacer.DecodePunycode(t.ToString())).ToArray();

                    foreach (var internetAddress in MimeMessage.To.Where(t => t is MailboxAddress))
                    {
                        var to = (MailboxAddress)internetAddress;
                        var decodedToAddress = PunyCodeReplacer.DecodePunycode(to.Address);
                        recipients.Remove(decodedToAddress.TrimEnd('.'));
                        recipients.Remove($"{decodedToAddress}.");
                    }
                }

                if (MimeMessage.Cc != null)
                {
                    Cc = MimeMessage.Cc.Select(t => PunyCodeReplacer.DecodePunycode(t.ToString())).ToArray();

                    foreach (var internetAddress in MimeMessage.Cc.Where(t => t is MailboxAddress))
                    {
                        var cc = (MailboxAddress)internetAddress;
                        var decodedCCAddress = PunyCodeReplacer.DecodePunycode(cc.Address);
                        recipients.Remove(decodedCCAddress.TrimEnd('.'));
                        recipients.Remove($"{decodedCCAddress}.");
                    }
                }

                Bcc = recipients.ToArray();

                Headers = MimeMessage.Headers.Select(h => new Header { Name = h.Field, Value = PunyCodeReplacer.DecodePunycode(h.Value) }).ToList();
                Parts.Add(HandleMimeEntity(MimeMessage.Body));
                if (MimeMessage.Body != null && MimeEntityVisitor.IsDeeperThan(MimeMessage.Body, MimeEntityVisitor.MaxSummaryDepth))
                {
                    Warnings.Add(new MessageWarning { Details = $"The message nests MIME parts deeper than {MimeEntityVisitor.MaxSummaryDepth} levels; deeper parts are not listed. Download the raw message to see them." });
                }

                HasHtmlBody = MimeMessage.HtmlBody != null;
                HasPlainTextBody = MimeMessage.TextBody != null;

                var duplicateCids = Parts.Flatten(p => p.ChildParts)
                    .Where(p => !string.IsNullOrEmpty(p.ContentId))
                    .GroupBy(p => p.ContentId)
                    .Where(g => g.Count() > 1)
                    .Select(g => g.Key)
                    .ToList();

                if (duplicateCids.Any())
                {
                    Warnings.Add(new MessageWarning { Details = $"Non unique MIME Content-Id headers found: {string.Join(", ", duplicateCids.Select(cid => string.Concat("'", cid, "'")))}" });
                }
            }
        }

        public string SessionEncoding { get; set; }

        public bool? EightBitTransport { get; set; }


        private MessageEntitySummary HandleMimeEntity(MimeEntity entity)
        {
            var index = 0;

            return MimeEntityVisitor.VisitWithResults<MessageEntitySummary>(entity, (e, p) =>
           {
               var fileName = PunyCodeReplacer.DecodePunycode(!string.IsNullOrEmpty(e.ContentDisposition?.FileName)
            ? e.ContentDisposition?.FileName
            : e.ContentType?.Name);

               var result = new MessageEntitySummary
               {
                   MessageId = Id,
                   Id = index.ToString(),
                   ContentId = e.ContentId,
                   Name = (fileName ?? e.ContentId ?? index.ToString()) + " - " + e.ContentType.MimeType,
                   Headers = e.Headers.Select(h => new Header { Name = h.Field, Value = PunyCodeReplacer.DecodePunycode(h.Value) }).ToList(),
                   ChildParts = new List<MessageEntitySummary>(),
                   Attachments = new List<AttachmentSummary>(),
                   Warnings = new List<MessageWarning>(),
                   Size = e.ToString().Length,
                   IsAttachment = (e.ContentDisposition?.Disposition != "inline" && !string.IsNullOrEmpty(fileName)) || e.ContentDisposition?.Disposition == "attachment",
                   MimeEntity = e
               };

               if (p != null)
               {
                   p.ChildParts.Add(result);

                   if (result.IsAttachment)
                   {
                       if (e.ContentDisposition?.Disposition != "attachment")
                       {
                           result.Warnings.Add(new MessageWarning { Details = $"Attachment '{fileName}' should have \"Content-Disposition: attachment\" header." });
                       }

                       if (string.IsNullOrEmpty(fileName))
                       {
                           result.Warnings.Add(new MessageWarning { Details = $"Attachment with content ID '{e.ContentId}' should have filename specified in either 'Content-Type' or 'Content-Disposition' header." });
                       }

                       p.Attachments.Add(new AttachmentSummary()
                       {
                           Id = result.Id,
                           ContentId = result.ContentId,
                           FileName = fileName,
                           Url = $"api/messages/{Id}/part/{result.Id}/content?download=true"
                       });
                   }
               }

               index++;
               return result;
           }, MimeEntityVisitor.MaxSummaryDepth);

        }

        internal static FileStreamResult GetPartContent(Message result, string cid, bool download= false)
        {
            var contentEntity = GetPart(result, cid);

            if (contentEntity is MimePart mimePart && mimePart.Content != null)
            {
                string fileDownloadName = null;
                string mimeType = contentEntity.ContentType?.MimeType ?? "application/octet-stream";

                // Etap 10c (ADR-029): typ spoza listy bezpiecznych do podglądu jest zawsze wysyłany jako załącznik
                // (Content-Disposition: attachment), także przy download=false.
                if (download || !Huherko.FakeSmtp.Server.Html.ContentSecurityHeaders.MayBeShownInline(mimeType))
                {
                    fileDownloadName = Huherko.FakeSmtp.Server.Html.ContentSecurityHeaders.SafeDownloadName(mimePart.FileName,
                        (contentEntity.ContentId ?? "content") + (MimeTypes.TryGetExtension(mimePart.ContentType.MimeType, out string extn) ? extn : ""));
                }


                return new FileStreamResult(mimePart.Content.Open(), mimeType)
                {
                    FileDownloadName = fileDownloadName
                };
            }
            else
            {
                var outputStream = new MemoryStream();
                contentEntity.WriteTo(outputStream, true);
                outputStream.Seek(0, SeekOrigin.Begin);

                string entityMimeType = contentEntity.ContentType?.MimeType ?? "application/octet-stream";
                return new FileStreamResult(outputStream, entityMimeType)
                {
                    // Etap 10c: części złożone (multipart/*, message/rfc822) nigdy nie są wyświetlane inline.
                    FileDownloadName = (contentEntity.ContentId ?? "content") + (MimeTypes.TryGetExtension(entityMimeType, out string entityExtn) ? entityExtn : ".bin")
                };
            }
        }

        public bool HasHtmlBody { get; set; }

        public bool HasPlainTextBody { get; set; }

        internal static string GetPartContentAsText(Message result, string id)
        {
            var contentEntity = GetPart(result, id);

            if (contentEntity is MimePart part && part.Content != null)
            {
                var encoding = part.ContentType.CharsetEncoding ?? ApiModel.Message.GetSessionEncodingOrAssumed(result);
                using var reader = new StreamReader(part.Content.Open(), encoding);
                return reader.ReadToEnd();
            }

            return contentEntity.ToString();

        }

        internal static Encoding GetSessionEncodingOrAssumed(Message result)
        {
            return !string.IsNullOrEmpty(result.SessionEncoding) ? Encoding.GetEncoding(result.SessionEncoding) : Encoding.Latin1;
        }

        /// <summary>
        /// Decodes the whole message source (headers and bodies) to text. A multipart message has no charset of its
        /// own and the session encoding is Latin-1 unless the client declared BODY=8BITMIME, so decoding 8-bit UTF-8
        /// parts with it produced mojibake ("ą" became "Ä", QA-001). Without a declared charset a source that is valid
        /// UTF-8 is read as UTF-8; anything else keeps the previous behaviour (session encoding).
        /// </summary>
        internal static string DecodeSourceText(Message message, byte[] data, Encoding declaredCharset)
        {
            if (declaredCharset != null)
            {
                return declaredCharset.GetString(data);
            }

            try
            {
                return new UTF8Encoding(false, true).GetString(data);
            }
            catch (DecoderFallbackException)
            {
                return GetSessionEncodingOrAssumed(message).GetString(data);
            }
        }


        internal static string GetPartSource(Message message, string id)
        {
            var contentEntity = GetPart(message, id);
            using (MemoryStream ms = new MemoryStream())
            {
                contentEntity.WriteTo(ms, false);
                var encoding = contentEntity.ContentType.CharsetEncoding ?? ApiModel.Message.GetSessionEncodingOrAssumed(message);
                return encoding.GetString(ms.GetBuffer());
            }

        }


        private static MimeEntity GetPart(Message message, string id)
        {
            var part = message.Parts.Flatten(p => p.ChildParts).SingleOrDefault(p => p.Id == id);

            if (part == null)
            {
                throw new FileNotFoundException($"Part with id '{id}' in message {message.Id} is not found");
            }

            return part.MimeEntity;
        }

        public Guid Id { get; set; }

        public string From { get; set; }
        public string[] To { get; set; }
        public string[] Cc { get; set; }
        public string[] Bcc { get; set; }
        public string[] DeliveredTo { get; set; }
        public DateTime ReceivedDate { get; set; }

        public bool SecureConnection { get; set; }

        public string Subject { get; set; }

        public List<MessageEntitySummary> Parts { get; set; }

        public List<Header> Headers { get; set; }

        public string MimeParseError { get; set; }

        public string RelayError { get; set; }
        
        public List<MessageWarning> Warnings { get; set; } = new List<MessageWarning>();

        [JsonIgnore]
        internal MimeMessage MimeMessage { get; set; }

        internal byte[] Data { get; set; }

        [JsonIgnore]
        string ICacheByKey.CacheKey => Id.ToString() + "v5";
    }
}
