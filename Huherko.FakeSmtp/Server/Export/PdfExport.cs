using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Export.Pdf;
using MimeKit;

namespace Huherko.FakeSmtp.Server.Export
{
    /// <summary>Options of the PDF export (request option keys are case-insensitive, values "true"/"false" or a word).</summary>
    internal sealed class PdfExportOptions
    {
        public bool Combined { get; init; } = true;

        public bool Headers { get; init; } = true;

        public bool MessageId { get; init; }

        public bool Folder { get; init; } = true;

        public bool ExportDate { get; init; } = true;

        public bool PageNumbers { get; init; } = true;

        public bool TitlePage { get; init; }

        public bool TableOfContents { get; init; }

        public bool Landscape { get; init; }

        /// <summary>"list" (names and sizes), "embed" (files attached inside the PDF) or "none".</summary>
        public string Attachments { get; init; } = "list";

        public static PdfExportOptions From(IDictionary<string, string> options)
        {
            string Get(string key)
            {
                if (options == null)
                {
                    return null;
                }

                foreach (KeyValuePair<string, string> pair in options)
                {
                    if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
                    {
                        return pair.Value?.Trim().ToLowerInvariant();
                    }
                }

                return null;
            }

            bool Flag(string key, bool fallback) => Get(key) switch { "true" => true, "false" => false, _ => fallback };

            string attachments = Get("attachments");
            return new PdfExportOptions
            {
                Combined = Get("pdfmode") != "zip",
                Headers = Flag("headers", true),
                MessageId = Flag("messageid", false),
                Folder = Flag("folder", true),
                ExportDate = Flag("exportdate", true),
                PageNumbers = Flag("pagenumbers", true),
                TitlePage = Flag("titlepage", false),
                TableOfContents = Flag("toc", false),
                Landscape = Get("orientation") == "landscape",
                Attachments = attachments == "embed" || attachments == "none" ? attachments : "list",
            };
        }

        internal PdfDocumentOptions ToDocument(string title, DateTime exportedAt, bool combined)
        {
            var document = new PdfDocumentOptions
            {
                Title = title,
                Landscape = Landscape,
                PageNumbers = PageNumbers,
                TitlePage = combined && TitlePage,
                TableOfContents = combined && TableOfContents,
                ExportDate = exportedAt,
            };
            return document;
        }
    }

    /// <summary>Draws one message into a PDF. Only visible text is used: HTML is reduced to text, nothing is fetched or executed.</summary>
    internal static class PdfMessageRenderer
    {
        public const int MaxBodyCharacters = 300_000;
        public const long MaxEmbeddedFileBytes = 10L * 1024 * 1024;
        public const long MaxEmbeddedTotalBytes = 50L * 1024 * 1024;

        private static readonly string[] Keys = { "subject", "from", "to", "cc", "bcc", "sentDate", "receivedDate", "messageId", "folder", "bodyText", "bodyHtml" };
        private static readonly IReadOnlyList<ExportColumn> Columns = Resolve();

        private static IReadOnlyList<ExportColumn> Resolve()
        {
            ExportColumns.TryResolve(Keys, out List<ExportColumn> columns, out _);
            return columns;
        }

        private static string Text(object value) => value switch
        {
            null => string.Empty,
            DateTime d => d.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC",
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
        };

        public static string FormatSize(long bytes)
        {
            if (bytes < 1024)
            {
                return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            }

            if (bytes < 1024 * 1024)
            {
                return (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " KB";
            }

            return (bytes / 1024.0 / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " MB";
        }

        public static string EntryName(string subject, DateTime received)
        {
            var name = new StringBuilder();
            foreach (char c in subject ?? string.Empty)
            {
                name.Append(char.IsLetterOrDigit(c) || c == ' ' || c == '.' || c == '-' || c == '_' || c == '(' || c == ')' ? c : '_');
            }

            string cleaned = name.ToString().Trim(' ', '.');
            if (cleaned.Length > 60)
            {
                cleaned = cleaned.Substring(0, 60).Trim(' ', '.');
            }

            if (cleaned.Length == 0)
            {
                cleaned = "message";
            }

            return cleaned + " (" + received.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ").pdf";
        }

        public static void Render(PdfDocument document, ExportMessageData data, AccessPrincipal principal, PdfExportOptions options, DateTime exportedAt)
        {
            object[] values = ExportRowBuilder.Build(Columns, data, principal);
            string Value(string key) => Text(values[Array.IndexOf(Keys, key)]);

            string subject = Value("subject");
            document.StartSection(subject);
            document.Paragraph(subject.Length == 0 ? "(no subject)" : subject, 14, bold: true);
            document.Gap(4);
            if (options.Headers)
            {
                Field(document, "From", Value("from"));
                Field(document, "To", Value("to"));
                Field(document, "Cc", Value("cc"));
                Field(document, "Bcc", Value("bcc"));
                Field(document, "Date", Value("sentDate").Length > 0 ? Value("sentDate") : Value("receivedDate"));
            }

            if (options.MessageId)
            {
                Field(document, "Message-ID", Value("messageId"));
            }

            if (options.Folder)
            {
                Field(document, "Folder", Value("folder"));
            }

            if (options.ExportDate)
            {
                Field(document, "Exported", exportedAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC");
            }

            document.Rule();
            document.Gap(4);

            string body = Value("bodyText");
            bool fromHtml = false;
            if (string.IsNullOrWhiteSpace(body))
            {
                body = HtmlText.ToText(Value("bodyHtml"));
                fromHtml = body.Length > 0;
            }

            if (string.IsNullOrWhiteSpace(body))
            {
                document.Paragraph("(no text content)", 10, gray: 0.45f);
            }
            else
            {
                if (fromHtml)
                {
                    document.Paragraph("HTML message shown as plain text: formatting and images are not included.", 8, gray: 0.45f);
                    document.Gap(3);
                }

                if (body.Length > MaxBodyCharacters)
                {
                    body = body.Substring(0, MaxBodyCharacters) + "\n[... the message text was cut at " + MaxBodyCharacters.ToString(CultureInfo.InvariantCulture) + " characters ...]";
                }

                document.Paragraph(body);
            }

            if (options.Attachments != "none")
            {
                RenderAttachments(document, data, options);
            }
        }

        private static void Field(PdfDocument document, string label, string value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                document.Field(label, value);
            }
        }

        private static void RenderAttachments(PdfDocument document, ExportMessageData data, PdfExportOptions options)
        {
            MimeMessage mime = ExportRowBuilder.ParseMime(data.Message);
            List<MimePart> parts = ExportRowBuilder.Attachments(mime).ToList();
            if (parts.Count == 0)
            {
                return;
            }

            document.Gap(8);
            document.Paragraph("Attachments (" + parts.Count.ToString(CultureInfo.InvariantCulture) + ")", 10.5f, bold: true);
            foreach (MimePart part in parts)
            {
                string name = ExportRowBuilder.AttachmentName(part);
                long size = ExportRowBuilder.DecodedSize(part);
                string note = string.Empty;
                if (options.Attachments == "embed")
                {
                    if (size > MaxEmbeddedFileBytes || document.AttachmentBytes + size > MaxEmbeddedTotalBytes)
                    {
                        note = ", not embedded: too large";
                    }
                    else
                    {
                        try
                        {
                            if (part.Content == null)
                            {
                                throw new InvalidOperationException("The attachment has no content.");
                            }

                            using var buffer = new MemoryStream();
                            part.Content.DecodeTo(buffer);
                            document.Attach(name.Length == 0 ? "attachment" : name, buffer.ToArray());
                            note = ", embedded in this PDF";
                        }
                        catch (Exception e) when (e is FormatException || e is InvalidOperationException || e is IOException)
                        {
                            note = ", not embedded: unreadable";
                        }
                    }
                }

                document.Paragraph("• " + (name.Length == 0 ? "(unnamed)" : name) + " (" + (part.ContentType?.MimeType ?? "unknown type") + ", " + FormatSize(size) + note + ")", 9.5f, indent: 8);
            }
        }
    }
}
