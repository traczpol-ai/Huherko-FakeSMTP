using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Huherko.FakeSmtp.Server.Export.Pdf
{
    /// <summary>Writes the object structure of a PDF 1.7 file (objects, streams, cross-reference table, trailer).</summary>
    internal sealed class PdfObjectWriter
    {
        private readonly Stream stream;
        private readonly List<long> offsets = new();
        private long position;

        public PdfObjectWriter(Stream stream)
        {
            this.stream = stream;
            WriteBytes(Encoding.ASCII.GetBytes("%PDF-1.7\n%"));
            WriteBytes(new byte[] { 0xE2, 0xE3, 0xCF, 0xD3, 0x0A });
        }

        public static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        /// <summary>UTF-16BE hex string, safe for any text (titles, file names).</summary>
        public static string HexString(string text)
        {
            var builder = new StringBuilder("<FEFF");
            foreach (char c in text ?? string.Empty)
            {
                builder.Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
            }

            return builder.Append('>').ToString();
        }

        public int Reserve()
        {
            offsets.Add(-1);
            return offsets.Count;
        }

        public void Object(int id, string body)
        {
            Begin(id);
            WriteBytes(Encoding.ASCII.GetBytes(body));
            End();
        }

        public void StreamObject(int id, string dictionaryEntries, byte[] payload, bool deflate)
        {
            byte[] bytes = payload;
            if (deflate)
            {
                using var buffer = new MemoryStream();
                using (var z = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
                {
                    z.Write(payload, 0, payload.Length);
                }

                bytes = buffer.ToArray();
            }

            Begin(id);
            WriteBytes(Encoding.ASCII.GetBytes("<< " + dictionaryEntries + (deflate ? " /Filter /FlateDecode" : string.Empty) + " /Length " + bytes.Length.ToString(CultureInfo.InvariantCulture) + " >>\nstream\n"));
            WriteBytes(bytes);
            WriteBytes(Encoding.ASCII.GetBytes("\nendstream"));
            End();
        }

        public void Finish(int rootId, int infoId)
        {
            long xref = position;
            var builder = new StringBuilder();
            builder.Append("xref\n0 ").Append(offsets.Count + 1).Append('\n');
            builder.Append("0000000000 65535 f \n");
            foreach (long offset in offsets)
            {
                if (offset < 0)
                {
                    throw new InvalidOperationException("A PDF object was reserved but never written.");
                }

                builder.Append(offset.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
            }

            builder.Append("trailer\n<< /Size ").Append(offsets.Count + 1).Append(" /Root ").Append(rootId).Append(" 0 R /Info ").Append(infoId).Append(" 0 R >>\nstartxref\n")
                .Append(xref.ToString(CultureInfo.InvariantCulture)).Append("\n%%EOF\n");
            WriteBytes(Encoding.ASCII.GetBytes(builder.ToString()));
        }

        private void Begin(int id)
        {
            offsets[id - 1] = position;
            WriteBytes(Encoding.ASCII.GetBytes(id.ToString(CultureInfo.InvariantCulture) + " 0 obj\n"));
        }

        private void End() => WriteBytes(Encoding.ASCII.GetBytes("\nendobj\n"));

        private void WriteBytes(byte[] bytes)
        {
            stream.Write(bytes, 0, bytes.Length);
            position += bytes.Length;
        }
    }
}
