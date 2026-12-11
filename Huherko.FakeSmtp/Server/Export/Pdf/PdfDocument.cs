using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Huherko.FakeSmtp.Server.Export.Pdf
{
    /// <summary>The bundled fonts (DejaVu Sans, Bitstream Vera licence, see Server/Export/Fonts), loaded once.</summary>
    internal static class PdfFonts
    {
        private static readonly Lazy<TrueTypeFont[]> Loaded = new(() => new[] { Read("Huherko.FakeSmtp.Fonts.DejaVuSans.ttf"), Read("Huherko.FakeSmtp.Fonts.DejaVuSans-Bold.ttf") });

        public static TrueTypeFont Regular => Loaded.Value[0];

        public static TrueTypeFont Bold => Loaded.Value[1];

        private static TrueTypeFont Read(string name)
        {
            using Stream stream = typeof(PdfFonts).GetTypeInfo().Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException("The embedded font " + name + " is missing.");
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return TrueTypeFont.Load(buffer.ToArray());
        }
    }

    internal sealed class PdfDocumentOptions
    {
        public string Title { get; set; } = "Exported messages";

        public bool Landscape { get; set; }

        public bool PageNumbers { get; set; } = true;

        public bool TitlePage { get; set; }

        public bool TableOfContents { get; set; }

        public DateTime? ExportDate { get; set; }

        /// <summary>Lines shown on the title page below the title.</summary>
        public List<string> TitleLines { get; } = new();
    }

    /// <summary>
    /// A small text-only PDF writer: A4 pages, wrapped text in an embedded subset of DejaVu Sans (Polish and other Latin-script text),
    /// bookmarks, an optional title page and table of contents with internal links, page numbers and embedded attachment files.
    /// There are no scripts, forms, external links or external resources.
    /// </summary>
    internal sealed class PdfDocument
    {
        private const float Margin = 48;
        private const float BottomMargin = 52;
        private const int FontRegular = 0;
        private const int FontBold = 1;

        private sealed class PageData
        {
            public StringBuilder Text { get; } = new();

            public List<(float X1, float Y1, float X2, float Y2, int Target)> Links { get; } = new();
        }

        private readonly PdfDocumentOptions options;
        private readonly TrueTypeFont[] fonts = { PdfFonts.Regular, PdfFonts.Bold };
        private readonly Dictionary<ushort, int>[] used = { new(), new() };
        private readonly List<PageData> pages = new();
        private readonly List<(string Title, int Page)> entries = new();
        private readonly List<(string Name, byte[] Data)> attachments = new();
        private readonly float pageWidth;
        private readonly float pageHeight;
        private PageData current;
        private float y;

        public PdfDocument(PdfDocumentOptions options)
        {
            this.options = options;
            pageWidth = options.Landscape ? 841.89f : 595.28f;
            pageHeight = options.Landscape ? 595.28f : 841.89f;
        }

        public int PageCount => pages.Count;

        public int SectionCount => entries.Count;

        public long AttachmentBytes => attachments.Sum(a => (long)a.Data.Length);

        /// <summary>Replaces anything the font cannot show with '?', removes control and invisible characters, expands tabs.</summary>
        public string Clean(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            var builder = new StringBuilder(text.Length);
            foreach (Rune rune in text.EnumerateRunes())
            {
                int value = rune.Value;
                if (value == '\n')
                {
                    builder.Append('\n');
                }
                else if (value == '\t')
                {
                    builder.Append("    ");
                }
                else if (value < 32 || value == 0x7F || (value >= 0x80 && value < 0xA0) || Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format)
                {
                    continue;
                }
                else if (value > 0xFFFF || fonts[FontRegular].GlyphFor(value) == 0)
                {
                    builder.Append('?');
                }
                else
                {
                    builder.Append((char)value);
                }
            }

            return builder.ToString();
        }

        private float Advance(char c, int font, float size)
        {
            TrueTypeFont f = fonts[font];
            return f.Advance(f.GlyphFor(c)) * size / f.UnitsPerEm;
        }

        public float Width(string text, int font, float size)
        {
            float total = 0;
            foreach (char c in text)
            {
                total += Advance(c, font, size);
            }

            return total;
        }

        private List<string> Wrap(string line, int font, float size, float maxWidth)
        {
            var lines = new List<string>();
            int start = 0;
            int lastSpace = -1;
            float width = 0;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                float cw = Advance(c, font, size);
                if (width + cw > maxWidth && i > start)
                {
                    int breakAt = lastSpace > start ? lastSpace : i;
                    lines.Add(line.Substring(start, breakAt - start).TrimEnd());
                    start = lastSpace > start ? lastSpace + 1 : i;
                    lastSpace = -1;
                    width = Width(line.Substring(start, i - start), font, size);
                }

                if (c == ' ')
                {
                    lastSpace = i;
                }

                width += cw;
            }

            lines.Add(line.Substring(start));
            return lines;
        }

        private void NewPage()
        {
            current = new PageData();
            pages.Add(current);
            y = pageHeight - Margin;
        }

        private void Ensure(float height)
        {
            if (current == null || y - height < BottomMargin)
            {
                NewPage();
            }
        }

        private void Draw(PageData page, string text, int font, float size, float x, float baseline, float gray)
        {
            if (text.Length == 0)
            {
                return;
            }

            var hex = new StringBuilder(text.Length * 4);
            foreach (char c in text)
            {
                ushort glyph = fonts[font].GlyphFor(c);
                used[font][glyph] = c;
                hex.Append(glyph.ToString("X4", CultureInfo.InvariantCulture));
            }

            page.Text.Append("q ").Append(PdfObjectWriter.Number(gray)).Append(" g BT /F").Append(font + 1).Append(' ').Append(PdfObjectWriter.Number(size)).Append(" Tf ")
                .Append(PdfObjectWriter.Number(x)).Append(' ').Append(PdfObjectWriter.Number(baseline)).Append(" Td <").Append(hex).Append("> Tj ET Q\n");
        }

        /// <summary>Starts a new page for one message (or other section) and adds it to the bookmarks and table of contents.</summary>
        public void StartSection(string title)
        {
            NewPage();
            entries.Add((Clean(title).Replace('\n', ' ').Trim(), pages.Count - 1));
        }

        public void Gap(float height) => y -= height;

        public void Paragraph(string text, float size = 10, bool bold = false, float gray = 0, float indent = 0)
        {
            float leading = size * 1.35f;
            float maxWidth = pageWidth - 2 * Margin - indent;
            foreach (string raw in Clean(text).Split('\n'))
            {
                foreach (string line in Wrap(raw, bold ? FontBold : FontRegular, size, maxWidth))
                {
                    Ensure(leading);
                    y -= leading;
                    Draw(current, line, bold ? FontBold : FontRegular, size, Margin + indent, y, gray);
                }
            }
        }

        /// <summary>A header line: bold label on the left, wrapped value to its right.</summary>
        public void Field(string label, string value, float size = 9.5f)
        {
            const float labelWidth = 78;
            float leading = size * 1.4f;
            float maxWidth = pageWidth - 2 * Margin - labelWidth;
            bool first = true;
            foreach (string raw in Clean(value).Split('\n'))
            {
                foreach (string line in Wrap(raw, FontRegular, size, maxWidth))
                {
                    Ensure(leading);
                    y -= leading;
                    if (first)
                    {
                        Draw(current, Clean(label), FontBold, size, Margin, y, 0.25f);
                        first = false;
                    }

                    Draw(current, line, FontRegular, size, Margin + labelWidth, y, 0);
                }
            }
        }

        public void Rule()
        {
            Ensure(8);
            y -= 5;
            current.Text.Append("q 0.7 G 0.5 w ").Append(PdfObjectWriter.Number(Margin)).Append(' ').Append(PdfObjectWriter.Number(y)).Append(" m ")
                .Append(PdfObjectWriter.Number(pageWidth - Margin)).Append(' ').Append(PdfObjectWriter.Number(y)).Append(" l S Q\n");
            y -= 5;
        }

        /// <summary>Embeds a file in the PDF (opened from the attachments pane of a PDF reader).</summary>
        public void Attach(string name, byte[] content) => attachments.Add((name, content));

        public void Save(Stream output)
        {
            List<PageData> content = pages;
            var front = new List<PageData>();
            if (options.TitlePage)
            {
                front.Add(BuildTitlePage());
            }

            int offset = front.Count;
            if (options.TableOfContents && entries.Count > 0)
            {
                const float lineHeight = 14;
                int perPage = Math.Max(1, (int)((pageHeight - Margin - BottomMargin - 40) / lineHeight));
                int tocPages = (entries.Count + perPage - 1) / perPage;
                offset += tocPages;
                BuildToc(front, perPage, lineHeight, offset);
            }

            var all = new List<PageData>(front);
            all.AddRange(content);
            if (all.Count == 0)
            {
                all.Add(new PageData());
            }

            if (options.PageNumbers)
            {
                for (int i = 0; i < all.Count; i++)
                {
                    string label = "Page " + (i + 1).ToString(CultureInfo.InvariantCulture) + " of " + all.Count.ToString(CultureInfo.InvariantCulture);
                    Draw(all[i], label, FontRegular, 8, (pageWidth - Width(label, FontRegular, 8)) / 2, 28, 0.4f);
                }
            }

            Write(output, all, offset);
        }

        private PageData BuildTitlePage()
        {
            PageData saved = current;
            float savedY = y;
            var page = new PageData();
            float baseline = pageHeight * 0.62f;
            foreach (string line in Wrap(Clean(options.Title), FontBold, 24, pageWidth - 2 * Margin))
            {
                Draw(page, line, FontBold, 24, (pageWidth - Width(line, FontBold, 24)) / 2, baseline, 0);
                baseline -= 32;
            }

            baseline -= 12;
            foreach (string raw in options.TitleLines)
            {
                foreach (string line in Wrap(Clean(raw), FontRegular, 11, pageWidth - 2 * Margin))
                {
                    Draw(page, line, FontRegular, 11, (pageWidth - Width(line, FontRegular, 11)) / 2, baseline, 0.25f);
                    baseline -= 17;
                }
            }

            current = saved;
            y = savedY;
            return page;
        }

        private void BuildToc(List<PageData> front, int perPage, float lineHeight, int offset)
        {
            for (int first = 0; first < entries.Count; first += perPage)
            {
                var page = new PageData();
                float baseline = pageHeight - Margin - 8;
                Draw(page, first == 0 ? "Contents" : "Contents (continued)", FontBold, 16, Margin, baseline, 0);
                baseline -= 34;
                for (int i = first; i < Math.Min(entries.Count, first + perPage); i++)
                {
                    int number = offset + entries[i].Page + 1;
                    string pageText = number.ToString(CultureInfo.InvariantCulture);
                    float numberWidth = Width(pageText, FontRegular, 10);
                    string title = (i + 1).ToString(CultureInfo.InvariantCulture) + ". " + (entries[i].Title.Length == 0 ? "(no subject)" : entries[i].Title);
                    float maxWidth = pageWidth - 2 * Margin - numberWidth - 16;
                    while (title.Length > 1 && Width(title, FontRegular, 10) > maxWidth)
                    {
                        title = title.Substring(0, title.Length - 1);
                    }

                    Draw(page, title, FontRegular, 10, Margin, baseline, 0);
                    Draw(page, pageText, FontRegular, 10, pageWidth - Margin - numberWidth, baseline, 0);
                    page.Links.Add((Margin, baseline - 3, pageWidth - Margin, baseline + 10, offset + entries[i].Page));
                    baseline -= lineHeight;
                }

                front.Add(page);
            }
        }

        private void Write(Stream output, List<PageData> all, int offset)
        {
            var writer = new PdfObjectWriter(output);
            int catalog = writer.Reserve();
            int pagesNode = writer.Reserve();
            int info = writer.Reserve();
            int[] pageIds = all.Select(_ => writer.Reserve()).ToArray();
            int[] contentIds = all.Select(_ => writer.Reserve()).ToArray();
            int[] fontIds = { WriteFont(writer, FontRegular, "HFSREG+DejaVuSans"), WriteFont(writer, FontBold, "HFSBLD+DejaVuSans-Bold") };

            string resources = "/Resources << /Font << /F1 " + fontIds[0] + " 0 R /F2 " + fontIds[1] + " 0 R >> >>";
            string mediaBox = "/MediaBox [0 0 " + PdfObjectWriter.Number(pageWidth) + " " + PdfObjectWriter.Number(pageHeight) + "]";
            for (int i = 0; i < all.Count; i++)
            {
                var annots = new StringBuilder();
                foreach (var link in all[i].Links)
                {
                    annots.Append("<< /Type /Annot /Subtype /Link /Border [0 0 0] /Rect [").Append(PdfObjectWriter.Number(link.X1)).Append(' ').Append(PdfObjectWriter.Number(link.Y1)).Append(' ')
                        .Append(PdfObjectWriter.Number(link.X2)).Append(' ').Append(PdfObjectWriter.Number(link.Y2)).Append("] /Dest [").Append(pageIds[link.Target]).Append(" 0 R /Fit] >> ");
                }

                writer.Object(pageIds[i], "<< /Type /Page /Parent " + pagesNode + " 0 R " + mediaBox + " " + resources + " /Contents " + contentIds[i] + " 0 R"
                    + (annots.Length > 0 ? " /Annots [" + annots + "]" : string.Empty) + " >>");
                writer.StreamObject(contentIds[i], string.Empty, Encoding.ASCII.GetBytes(all[i].Text.ToString()), deflate: true);
            }

            writer.Object(pagesNode, "<< /Type /Pages /Count " + all.Count + " /Kids [" + string.Join(" ", pageIds.Select(id => id + " 0 R")) + "] >>");

            string outlinesEntry = string.Empty;
            if (entries.Count > 0)
            {
                int root = writer.Reserve();
                int[] items = entries.Select(_ => writer.Reserve()).ToArray();
                for (int i = 0; i < entries.Count; i++)
                {
                    string title = entries[i].Title.Length == 0 ? "(no subject)" : entries[i].Title;
                    writer.Object(items[i], "<< /Title " + PdfObjectWriter.HexString(title) + " /Parent " + root + " 0 R"
                        + (i > 0 ? " /Prev " + items[i - 1] + " 0 R" : string.Empty) + (i < items.Length - 1 ? " /Next " + items[i + 1] + " 0 R" : string.Empty)
                        + " /Dest [" + pageIds[offset + entries[i].Page] + " 0 R /Fit] >>");
                }

                writer.Object(root, "<< /Type /Outlines /First " + items[0] + " 0 R /Last " + items[items.Length - 1] + " 0 R /Count " + items.Length + " >>");
                outlinesEntry = " /Outlines " + root + " 0 R /PageMode /UseOutlines";
            }

            string namesEntry = string.Empty;
            if (attachments.Count > 0)
            {
                var names = new List<string>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var attachment in attachments.Select((a, index) => (a, index)))
                {
                    string name = string.IsNullOrWhiteSpace(attachment.a.Name) ? "attachment" : attachment.a.Name;
                    for (int n = 2; !seen.Add(name); n++)
                    {
                        name = Path.GetFileNameWithoutExtension(attachment.a.Name) + " (" + n.ToString(CultureInfo.InvariantCulture) + ")" + Path.GetExtension(attachment.a.Name);
                    }

                    int file = writer.Reserve();
                    int spec = writer.Reserve();
                    writer.StreamObject(file, "/Type /EmbeddedFile /Params << /Size " + attachment.a.Data.Length.ToString(CultureInfo.InvariantCulture) + " >>", attachment.a.Data, deflate: true);
                    writer.Object(spec, "<< /Type /Filespec /F " + PdfObjectWriter.HexString(name) + " /UF " + PdfObjectWriter.HexString(name) + " /EF << /F " + file + " 0 R >> >>");
                    names.Add(PdfObjectWriter.HexString(name) + " " + spec + " 0 R");
                }

                namesEntry = " /Names << /EmbeddedFiles << /Names [" + string.Join(" ", names) + "] >> >>";
            }

            writer.Object(catalog, "<< /Type /Catalog /Pages " + pagesNode + " 0 R" + outlinesEntry + namesEntry + " >>");
            DateTime created = options.ExportDate ?? DateTime.UtcNow;
            writer.Object(info, "<< /Title " + PdfObjectWriter.HexString(Clean(options.Title)) + " /Producer (Huherko FakeSMTP) /CreationDate (D:"
                + created.ToUniversalTime().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "Z) >>");
            writer.Finish(catalog, info);
        }

        private int WriteFont(PdfObjectWriter writer, int index, string baseName)
        {
            TrueTypeFont font = fonts[index];
            int type0 = writer.Reserve();
            int cid = writer.Reserve();
            int descriptor = writer.Reserve();
            int file = writer.Reserve();
            int toUnicode = writer.Reserve();
            ushort[] glyphs = used[index].Keys.OrderBy(g => g).ToArray();
            byte[] subset = font.Subset(glyphs);
            double scale = 1000.0 / font.UnitsPerEm;

            writer.StreamObject(file, "/Length1 " + subset.Length.ToString(CultureInfo.InvariantCulture), subset, deflate: true);
            writer.Object(descriptor, "<< /Type /FontDescriptor /FontName /" + baseName + " /Flags 4 /FontBBox [" + PdfObjectWriter.Number(font.XMin * scale) + " " + PdfObjectWriter.Number(font.YMin * scale)
                + " " + PdfObjectWriter.Number(font.XMax * scale) + " " + PdfObjectWriter.Number(font.YMax * scale) + "] /ItalicAngle 0 /Ascent " + PdfObjectWriter.Number(font.Ascent * scale)
                + " /Descent " + PdfObjectWriter.Number(font.Descent * scale) + " /CapHeight " + PdfObjectWriter.Number(font.Ascent * scale * 0.9) + " /StemV 80 /FontFile2 " + file + " 0 R >>");

            var widths = new StringBuilder();
            foreach (ushort glyph in glyphs)
            {
                widths.Append(glyph).Append(" [").Append(PdfObjectWriter.Number(Math.Round(font.Advance(glyph) * scale))).Append("] ");
            }

            writer.Object(cid, "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /" + baseName + " /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor "
                + descriptor + " 0 R /CIDToGIDMap /Identity /DW 0 /W [" + widths + "] >>");

            var cmap = new StringBuilder();
            cmap.Append("/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def ")
                .Append("/CMapName /Adobe-Identity-UCS def /CMapType 2 def 1 begincodespacerange <0000> <FFFF> endcodespacerange\n");
            for (int start = 0; start < glyphs.Length; start += 100)
            {
                ushort[] block = glyphs.Skip(start).Take(100).ToArray();
                cmap.Append(block.Length).Append(" beginbfchar\n");
                foreach (ushort glyph in block)
                {
                    cmap.Append('<').Append(glyph.ToString("X4", CultureInfo.InvariantCulture)).Append("> <").Append(used[index][glyph].ToString("X4", CultureInfo.InvariantCulture)).Append(">\n");
                }

                cmap.Append("endbfchar\n");
            }

            cmap.Append("endcmap CMapName currentdict /CMap defineresource pop end end");
            writer.StreamObject(toUnicode, string.Empty, Encoding.ASCII.GetBytes(cmap.ToString()), deflate: true);
            writer.Object(type0, "<< /Type /Font /Subtype /Type0 /BaseFont /" + baseName + " /Encoding /Identity-H /DescendantFonts [" + cid + " 0 R] /ToUnicode " + toUnicode + " 0 R >>");
            return type0;
        }
    }
}
