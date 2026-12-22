using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;

namespace Huherko.FakeSmtp.Server.Export
{
    public sealed class TabularOptions
    {
        public char Delimiter { get; set; } = ',';

        public bool Bom { get; set; }

        public bool Header { get; set; } = true;

        public bool SheetPerFolder { get; set; }

        /// <summary>Limit wierszy arkusza łącznie z nagłówkiem (XLSX: 1 048 576). Zmniejszany w testach.</summary>
        public int MaxRowsPerSheet { get; set; } = 1_048_576;

        public static TabularOptions From(IDictionary<string, string> options)
        {
            string Get(string key) => options != null && options.TryGetValue(key, out string v) ? v?.Trim().ToLowerInvariant() : null;
            return new TabularOptions
            {
                Delimiter = Get("delimiter") == "semicolon" ? ';' : ',',
                Bom = Get("bom") == "true",
                Header = Get("header") != "false",
                SheetPerFolder = Get("sheetperfolder") == "true" || Get("sheetPerFolder") == "true",
            };
        }
    }

    /// <summary>Zapis wierszy tabeli. Wartości: string, DateTime (UTC), long albo null.</summary>
    public interface ITabularWriter : IDisposable
    {
        /// <summary>Liczba komórek tekstowych skróconych do limitu formatu.</summary>
        int TruncatedCells { get; }

        void AddRow(string folder, object[] values);

        void Finish();
    }

    internal static class CellText
    {
        public static bool IsFormulaLike(string text) =>
            text.Length > 0 && (text[0] == '=' || text[0] == '+' || text[0] == '-' || text[0] == '@' || text[0] == '\t' || text[0] == '\r');

        public static string Date(DateTime value) => value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        /// <summary>
        /// The first <paramref name="length"/> characters, one fewer when the cut would split a surrogate pair (an emoji):
        /// half a pair is not valid in XML and made the whole export fail (S11-020).
        /// </summary>
        public static string Cut(string text, int length) =>
            text.Length <= length ? text : text.Substring(0, char.IsHighSurrogate(text[length - 1]) ? length - 1 : length);

        /// <summary>Usuwa znaki niedozwolone w XML 1.0 (sterujące poza tabulatorem, LF, CR oraz niesparowane surogaty).</summary>
        public static string XmlSafe(string text)
        {
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\t' || c == '\n' || c == '\r' || (c >= 0x20 && c <= 0xD7FF) || (c >= 0xE000 && c <= 0xFFFD))
                {
                    sb.Append(c);
                }
                else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    sb.Append(c).Append(text[i + 1]);
                    i++;
                }
            }

            return sb.ToString();
        }
    }

    /// <summary>CSV w UTF-8 z opcjonalnym BOM, cudzysłowami RFC 4180 i ochroną przed wstrzyknięciem formuł (apostrof przed =, +, -, @, tab, CR).</summary>
    public sealed class CsvTabularWriter : ITabularWriter
    {
        private readonly StreamWriter writer;
        private readonly char delimiter;

        public CsvTabularWriter(Stream output, IReadOnlyList<ExportColumn> columns, TabularOptions options)
        {
            delimiter = options.Delimiter;
            writer = new StreamWriter(output, new UTF8Encoding(options.Bom), 64 * 1024, leaveOpen: true) { NewLine = "\r\n" };
            if (options.Header)
            {
                WriteLine(columns.Select(c => (object)c.Label).ToArray(), protect: false);
            }
        }

        public int TruncatedCells => 0;

        public void AddRow(string folder, object[] values) => WriteLine(values, protect: true);

        private void WriteLine(object[] values, bool protect)
        {
            for (int i = 0; i < values.Length; i++)
            {
                if (i > 0)
                {
                    writer.Write(delimiter);
                }

                writer.Write(Format(values[i], protect));
            }

            writer.Write("\r\n");
        }

        private string Format(object value, bool protect)
        {
            string text = value switch
            {
                null => string.Empty,
                DateTime d => CellText.Date(d),
                long l => l.ToString(CultureInfo.InvariantCulture),
                int n => n.ToString(CultureInfo.InvariantCulture),
                _ => value.ToString(),
            };

            if (protect && value is string && CellText.IsFormulaLike(text))
            {
                text = "'" + text;
            }

            bool quote = text.IndexOf(delimiter) >= 0 || text.IndexOf('"') >= 0 || text.IndexOf('\r') >= 0 || text.IndexOf('\n') >= 0;
            return quote ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
        }

        public void Finish() => writer.Flush();

        public void Dispose() => writer.Dispose();
    }

    /// <summary>
    /// Natywny XLSX (Office Open XML) pisany strumieniowo: tekst jako inlineStr (nigdy formuła), komórki zaczynające się od
    /// =, +, -, @ dostają styl quotePrefix, nagłówki z filtrem i zamrożonym wierszem, formaty dat i rozmiarów, szerokości kolumn,
    /// podział na arkusze przy limicie wierszy oraz opcjonalnie osobny arkusz na folder.
    /// </summary>
    public sealed class XlsxTabularWriter : ITabularWriter
    {
        public const int MaxCellChars = 32767;

        private const string Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private const int StyleDefault = 0, StyleHeader = 1, StyleDate = 2, StyleInteger = 3, StyleQuotePrefix = 4;

        private readonly ZipArchive zip;
        private readonly IReadOnlyList<ExportColumn> columns;
        private readonly TabularOptions options;
        private readonly List<string> sheetNames = new();
        private XmlWriter sheet;
        private Stream sheetStream;
        private int rowsInSheet;
        private string currentFolder;
        private bool sheetOpen;
        private bool finished;

        public XlsxTabularWriter(Stream output, IReadOnlyList<ExportColumn> columns, TabularOptions options)
        {
            zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
            this.columns = columns;
            this.options = options;
        }

        public int TruncatedCells { get; private set; }

        public void AddRow(string folder, object[] values)
        {
            string key = options.SheetPerFolder ? folder ?? string.Empty : null;
            if (!sheetOpen || (options.SheetPerFolder && key != currentFolder) || rowsInSheet >= options.MaxRowsPerSheet)
            {
                CloseSheet();
                OpenSheet(options.SheetPerFolder ? (string.IsNullOrEmpty(folder) ? "Messages" : folder) : "Messages");
                currentFolder = key;
            }

            WriteRow(values, header: false);
        }

        private void OpenSheet(string baseName)
        {
            string name = UniqueSheetName(baseName);
            sheetNames.Add(name);
            ZipArchiveEntry entry = zip.CreateEntry("xl/worksheets/sheet" + sheetNames.Count + ".xml", CompressionLevel.Optimal);
            sheetStream = entry.Open();
            sheet = XmlWriter.Create(sheetStream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), CloseOutput = false });
            sheet.WriteStartDocument(true);
            sheet.WriteStartElement("worksheet", Ns);
            sheet.WriteStartElement("sheetViews");
            sheet.WriteStartElement("sheetView");
            sheet.WriteAttributeString("workbookViewId", "0");
            if (options.Header)
            {
                sheet.WriteStartElement("pane");
                sheet.WriteAttributeString("ySplit", "1");
                sheet.WriteAttributeString("topLeftCell", "A2");
                sheet.WriteAttributeString("activePane", "bottomLeft");
                sheet.WriteAttributeString("state", "frozen");
                sheet.WriteEndElement();
            }

            sheet.WriteEndElement();
            sheet.WriteEndElement();
            sheet.WriteStartElement("cols");
            for (int i = 0; i < columns.Count; i++)
            {
                sheet.WriteStartElement("col");
                sheet.WriteAttributeString("min", (i + 1).ToString(CultureInfo.InvariantCulture));
                sheet.WriteAttributeString("max", (i + 1).ToString(CultureInfo.InvariantCulture));
                sheet.WriteAttributeString("width", WidthOf(columns[i]).ToString(CultureInfo.InvariantCulture));
                sheet.WriteAttributeString("customWidth", "1");
                sheet.WriteEndElement();
            }

            sheet.WriteEndElement();
            sheet.WriteStartElement("sheetData");
            sheetOpen = true;
            rowsInSheet = 0;
            if (options.Header)
            {
                WriteRow(columns.Select(c => (object)c.Label).ToArray(), header: true);
            }
        }

        private static int WidthOf(ExportColumn column)
        {
            if (column.IsBody)
            {
                return 60;
            }

            return column.Key switch
            {
                "subject" => 40,
                "from" or "to" or "cc" or "toEmails" or "fromEmail" or "attachmentNames" or "messageId" or "id" => 32,
                _ => column.Type switch
                {
                    ExportColumnType.DateTime => 20,
                    ExportColumnType.Bytes or ExportColumnType.Integer => 12,
                    _ => 22,
                },
            };
        }

        private string UniqueSheetName(string raw)
        {
            string name = new string(CellText.XmlSafe(raw ?? "Messages").Where(c => "[]:*?/\\".IndexOf(c) < 0 && c >= 0x20).ToArray()).Trim('\'', ' ');
            if (name.Length == 0)
            {
                name = "Messages";
            }

            string candidate = CellText.Cut(name, 31);
            int n = 2;
            while (sheetNames.Any(s => string.Equals(s, candidate, StringComparison.OrdinalIgnoreCase)))
            {
                string suffix = " (" + n++ + ")";
                candidate = CellText.Cut(name, 31 - suffix.Length) + suffix;
            }

            return candidate;
        }

        private static string ColumnLetters(int index)
        {
            var sb = new StringBuilder();
            for (int n = index + 1; n > 0; n = (n - 1) / 26)
            {
                sb.Insert(0, (char)('A' + (n - 1) % 26));
            }

            return sb.ToString();
        }

        private void WriteRow(object[] values, bool header)
        {
            rowsInSheet++;
            sheet.WriteStartElement("row");
            sheet.WriteAttributeString("r", rowsInSheet.ToString(CultureInfo.InvariantCulture));
            for (int i = 0; i < values.Length; i++)
            {
                object value = values[i];
                if (value == null)
                {
                    continue;
                }

                string reference = ColumnLetters(i) + rowsInSheet.ToString(CultureInfo.InvariantCulture);
                sheet.WriteStartElement("c");
                sheet.WriteAttributeString("r", reference);
                if (value is DateTime date)
                {
                    sheet.WriteAttributeString("s", StyleDate.ToString(CultureInfo.InvariantCulture));
                    double serial = (date.ToUniversalTime() - new DateTime(1899, 12, 30, 0, 0, 0, DateTimeKind.Utc)).TotalDays;
                    sheet.WriteElementString("v", serial.ToString("R", CultureInfo.InvariantCulture));
                }
                else if (value is long || value is int)
                {
                    sheet.WriteAttributeString("s", StyleInteger.ToString(CultureInfo.InvariantCulture));
                    sheet.WriteElementString("v", Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    string text = CellText.XmlSafe(value.ToString());
                    if (text.Length > MaxCellChars)
                    {
                        text = CellText.Cut(text, MaxCellChars - 1) + "…";
                        TruncatedCells++;
                    }

                    int style = header ? StyleHeader : (CellText.IsFormulaLike(text) ? StyleQuotePrefix : StyleDefault);
                    sheet.WriteAttributeString("t", "inlineStr");
                    if (style != StyleDefault)
                    {
                        sheet.WriteAttributeString("s", style.ToString(CultureInfo.InvariantCulture));
                    }

                    sheet.WriteStartElement("is");
                    sheet.WriteStartElement("t");
                    sheet.WriteAttributeString("xml", "space", null, "preserve");
                    sheet.WriteString(text);
                    sheet.WriteEndElement();
                    sheet.WriteEndElement();
                }

                sheet.WriteEndElement();
            }

            sheet.WriteEndElement();
        }

        private void CloseSheet()
        {
            if (!sheetOpen)
            {
                return;
            }

            sheet.WriteEndElement(); // sheetData
            if (options.Header && columns.Count > 0 && rowsInSheet > 1)
            {
                sheet.WriteStartElement("autoFilter");
                sheet.WriteAttributeString("ref", "A1:" + ColumnLetters(columns.Count - 1) + rowsInSheet.ToString(CultureInfo.InvariantCulture));
                sheet.WriteEndElement();
            }

            sheet.WriteEndElement(); // worksheet
            sheet.WriteEndDocument();
            sheet.Flush();
            sheet.Dispose();
            sheetStream.Dispose();
            sheetOpen = false;
        }

        public void Finish()
        {
            if (finished)
            {
                return;
            }

            if (!sheetOpen && sheetNames.Count == 0)
            {
                OpenSheet("Messages"); // eksport bez wierszy też daje poprawny skoroszyt z nagłówkiem
            }

            CloseSheet();
            WriteEntry("[Content_Types].xml", w =>
            {
                w.WriteStartElement("Types", "http://schemas.openxmlformats.org/package/2006/content-types");
                Default(w, "rels", "application/vnd.openxmlformats-package.relationships+xml");
                Default(w, "xml", "application/xml");
                Override(w, "/xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml");
                Override(w, "/xl/styles.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml");
                for (int i = 1; i <= sheetNames.Count; i++)
                {
                    Override(w, "/xl/worksheets/sheet" + i + ".xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml");
                }

                w.WriteEndElement();
            });
            WriteEntry("_rels/.rels", w =>
            {
                w.WriteStartElement("Relationships", "http://schemas.openxmlformats.org/package/2006/relationships");
                Relationship(w, "rId1", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument", "xl/workbook.xml");
                w.WriteEndElement();
            });
            WriteEntry("xl/workbook.xml", w =>
            {
                w.WriteStartElement("workbook", Ns);
                w.WriteStartElement("sheets");
                for (int i = 0; i < sheetNames.Count; i++)
                {
                    w.WriteStartElement("sheet");
                    w.WriteAttributeString("name", sheetNames[i]);
                    w.WriteAttributeString("sheetId", (i + 1).ToString(CultureInfo.InvariantCulture));
                    w.WriteAttributeString("r", "id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships", "rId" + (i + 1));
                    w.WriteEndElement();
                }

                w.WriteEndElement();
                w.WriteEndElement();
            });
            WriteEntry("xl/_rels/workbook.xml.rels", w =>
            {
                w.WriteStartElement("Relationships", "http://schemas.openxmlformats.org/package/2006/relationships");
                for (int i = 1; i <= sheetNames.Count; i++)
                {
                    Relationship(w, "rId" + i, "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet", "worksheets/sheet" + i + ".xml");
                }

                Relationship(w, "rId" + (sheetNames.Count + 1), "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles", "styles.xml");
                w.WriteEndElement();
            });
            WriteEntry("xl/styles.xml", WriteStyles);
            finished = true;
        }

        private static void Default(XmlWriter w, string ext, string type)
        {
            w.WriteStartElement("Default");
            w.WriteAttributeString("Extension", ext);
            w.WriteAttributeString("ContentType", type);
            w.WriteEndElement();
        }

        private static void Override(XmlWriter w, string part, string type)
        {
            w.WriteStartElement("Override");
            w.WriteAttributeString("PartName", part);
            w.WriteAttributeString("ContentType", type);
            w.WriteEndElement();
        }

        private static void Relationship(XmlWriter w, string id, string type, string target)
        {
            w.WriteStartElement("Relationship");
            w.WriteAttributeString("Id", id);
            w.WriteAttributeString("Type", type);
            w.WriteAttributeString("Target", target);
            w.WriteEndElement();
        }

        private void WriteEntry(string path, Action<XmlWriter> body)
        {
            using Stream s = zip.CreateEntry(path, CompressionLevel.Optimal).Open();
            using XmlWriter w = XmlWriter.Create(s, new XmlWriterSettings { Encoding = new UTF8Encoding(false), CloseOutput = false });
            w.WriteStartDocument(true);
            body(w);
            w.WriteEndDocument();
        }

        private static void WriteStyles(XmlWriter w)
        {
            w.WriteStartElement("styleSheet", Ns);
            w.WriteStartElement("numFmts");
            w.WriteAttributeString("count", "2");
            NumFmt(w, 164, "yyyy\\-mm\\-dd\\ hh:mm:ss");
            NumFmt(w, 165, "#,##0");
            w.WriteEndElement();
            w.WriteStartElement("fonts");
            w.WriteAttributeString("count", "2");
            Font(w, bold: false);
            Font(w, bold: true);
            w.WriteEndElement();
            w.WriteStartElement("fills");
            w.WriteAttributeString("count", "3");
            w.WriteStartElement("fill");
            w.WriteStartElement("patternFill");
            w.WriteAttributeString("patternType", "none");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteStartElement("fill");
            w.WriteStartElement("patternFill");
            w.WriteAttributeString("patternType", "gray125");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteStartElement("fill");
            w.WriteStartElement("patternFill");
            w.WriteAttributeString("patternType", "solid");
            w.WriteStartElement("fgColor");
            w.WriteAttributeString("rgb", "FFD9E1F2");
            w.WriteEndElement();
            w.WriteStartElement("bgColor");
            w.WriteAttributeString("indexed", "64");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteStartElement("borders");
            w.WriteAttributeString("count", "1");
            w.WriteStartElement("border");
            w.WriteElementString("left", string.Empty);
            w.WriteElementString("right", string.Empty);
            w.WriteElementString("top", string.Empty);
            w.WriteElementString("bottom", string.Empty);
            w.WriteElementString("diagonal", string.Empty);
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteStartElement("cellStyleXfs");
            w.WriteAttributeString("count", "1");
            Xf(w, 0, 0, 0, null, false, false, false);
            w.WriteEndElement();
            w.WriteStartElement("cellXfs");
            w.WriteAttributeString("count", "5");
            Xf(w, 0, 0, 0, 0, false, false, false);
            Xf(w, 0, 1, 2, 0, false, true, true);
            Xf(w, 164, 0, 0, 0, true, false, false);
            Xf(w, 165, 0, 0, 0, true, false, false);
            Xf(w, 0, 0, 0, 0, false, false, false, quotePrefix: true);
            w.WriteEndElement();
            w.WriteStartElement("cellStyles");
            w.WriteAttributeString("count", "1");
            w.WriteStartElement("cellStyle");
            w.WriteAttributeString("name", "Normal");
            w.WriteAttributeString("xfId", "0");
            w.WriteAttributeString("builtinId", "0");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
        }

        private static void NumFmt(XmlWriter w, int id, string code)
        {
            w.WriteStartElement("numFmt");
            w.WriteAttributeString("numFmtId", id.ToString(CultureInfo.InvariantCulture));
            w.WriteAttributeString("formatCode", code);
            w.WriteEndElement();
        }

        private static void Font(XmlWriter w, bool bold)
        {
            w.WriteStartElement("font");
            if (bold)
            {
                w.WriteElementString("b", string.Empty);
            }

            w.WriteStartElement("sz");
            w.WriteAttributeString("val", "11");
            w.WriteEndElement();
            w.WriteStartElement("name");
            w.WriteAttributeString("val", "Calibri");
            w.WriteEndElement();
            w.WriteEndElement();
        }

        private static void Xf(XmlWriter w, int numFmt, int font, int fill, int? xfId, bool applyNumFmt, bool applyFont, bool applyFill, bool quotePrefix = false)
        {
            w.WriteStartElement("xf");
            w.WriteAttributeString("numFmtId", numFmt.ToString(CultureInfo.InvariantCulture));
            w.WriteAttributeString("fontId", font.ToString(CultureInfo.InvariantCulture));
            w.WriteAttributeString("fillId", fill.ToString(CultureInfo.InvariantCulture));
            w.WriteAttributeString("borderId", "0");
            if (xfId.HasValue)
            {
                w.WriteAttributeString("xfId", xfId.Value.ToString(CultureInfo.InvariantCulture));
            }

            if (quotePrefix)
            {
                w.WriteAttributeString("quotePrefix", "1");
            }

            if (applyNumFmt)
            {
                w.WriteAttributeString("applyNumberFormat", "1");
            }

            if (applyFont)
            {
                w.WriteAttributeString("applyFont", "1");
            }

            if (applyFill)
            {
                w.WriteAttributeString("applyFill", "1");
            }

            w.WriteEndElement();
        }

        public void Dispose()
        {
            if (sheetOpen)
            {
                sheet.Dispose();
                sheetStream.Dispose();
                sheetOpen = false;
            }

            zip.Dispose();
        }
    }
}
