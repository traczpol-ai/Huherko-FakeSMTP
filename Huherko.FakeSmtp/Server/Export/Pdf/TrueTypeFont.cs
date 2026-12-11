using System;
using System.Collections.Generic;
using System.IO;

namespace Huherko.FakeSmtp.Server.Export.Pdf
{
    /// <summary>
    /// Minimal reader of TrueType (glyf) fonts: code point to glyph through cmap format 4, advance widths, and a subsetter that keeps
    /// glyph numbering (unused glyphs are emptied) so a PDF can embed only the glyphs it uses. ADR-064.
    /// </summary>
    internal sealed class TrueTypeFont
    {
        private readonly byte[] data;
        private readonly Dictionary<string, (int Offset, int Length)> tables = new(StringComparer.Ordinal);
        private readonly Dictionary<int, ushort> glyphCache = new();
        private readonly int cmapOffset;
        private readonly int hmtxOffset;
        private readonly int numHMetrics;
        private readonly int locaOffset;
        private readonly int glyfOffset;
        private readonly bool longLoca;

        private TrueTypeFont(byte[] data)
        {
            this.data = data;
            int count = U16(4);
            for (int i = 0; i < count; i++)
            {
                int record = 12 + i * 16;
                string tag = System.Text.Encoding.ASCII.GetString(data, record, 4);
                tables[tag] = ((int)U32(record + 8), (int)U32(record + 12));
            }

            foreach (string required in new[] { "head", "hhea", "maxp", "hmtx", "loca", "glyf", "cmap" })
            {
                if (!tables.ContainsKey(required))
                {
                    throw new InvalidDataException("The font has no '" + required + "' table.");
                }
            }

            int head = tables["head"].Offset;
            UnitsPerEm = U16(head + 18);
            longLoca = I16(head + 50) != 0;
            XMin = I16(head + 36);
            YMin = I16(head + 38);
            XMax = I16(head + 40);
            YMax = I16(head + 42);
            int hhea = tables["hhea"].Offset;
            Ascent = I16(hhea + 4);
            Descent = I16(hhea + 6);
            numHMetrics = U16(hhea + 34);
            NumGlyphs = U16(tables["maxp"].Offset + 4);
            hmtxOffset = tables["hmtx"].Offset;
            locaOffset = tables["loca"].Offset;
            glyfOffset = tables["glyf"].Offset;
            cmapOffset = FindCmap();
        }

        public int UnitsPerEm { get; }

        public int NumGlyphs { get; }

        public int XMin { get; }

        public int YMin { get; }

        public int XMax { get; }

        public int YMax { get; }

        public int Ascent { get; }

        public int Descent { get; }

        public static TrueTypeFont Load(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 12)
            {
                throw new InvalidDataException("Not a TrueType font.");
            }

            return new TrueTypeFont(bytes);
        }

        private int U16(int offset) => (data[offset] << 8) | data[offset + 1];

        private int I16(int offset) => (short)U16(offset);

        private uint U32(int offset) => ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16) | ((uint)data[offset + 2] << 8) | data[offset + 3];

        private int FindCmap()
        {
            int cmap = tables["cmap"].Offset;
            int count = U16(cmap + 2);
            int best = -1;
            for (int i = 0; i < count; i++)
            {
                int record = cmap + 4 + i * 8;
                int platform = U16(record);
                int encoding = U16(record + 2);
                int offset = cmap + (int)U32(record + 4);
                if (U16(offset) != 4)
                {
                    continue;
                }

                if (platform == 3 && encoding == 1)
                {
                    return offset;
                }

                if (platform == 0 && best < 0)
                {
                    best = offset;
                }
            }

            if (best < 0)
            {
                throw new InvalidDataException("The font has no Unicode cmap of format 4.");
            }

            return best;
        }

        /// <summary>Glyph number of a BMP code point, 0 when the font has no glyph for it.</summary>
        public ushort GlyphFor(int codePoint)
        {
            if (codePoint < 0 || codePoint > 0xFFFF)
            {
                return 0;
            }

            if (glyphCache.TryGetValue(codePoint, out ushort cached))
            {
                return cached;
            }

            ushort result = 0;
            int segCount = U16(cmapOffset + 6) / 2;
            int endCodes = cmapOffset + 14;
            int startCodes = endCodes + segCount * 2 + 2;
            int deltas = startCodes + segCount * 2;
            int rangeOffsets = deltas + segCount * 2;
            for (int i = 0; i < segCount; i++)
            {
                if (U16(endCodes + i * 2) < codePoint)
                {
                    continue;
                }

                int start = U16(startCodes + i * 2);
                if (start <= codePoint)
                {
                    int delta = U16(deltas + i * 2);
                    int rangeOffset = U16(rangeOffsets + i * 2);
                    if (rangeOffset == 0)
                    {
                        result = (ushort)((codePoint + delta) & 0xFFFF);
                    }
                    else
                    {
                        int address = rangeOffsets + i * 2 + rangeOffset + (codePoint - start) * 2;
                        if (address + 1 < data.Length)
                        {
                            int glyph = U16(address);
                            result = glyph == 0 ? (ushort)0 : (ushort)((glyph + delta) & 0xFFFF);
                        }
                    }
                }

                break;
            }

            glyphCache[codePoint] = result;
            return result;
        }

        /// <summary>Advance width in font units.</summary>
        public int Advance(ushort glyph)
        {
            int index = glyph < numHMetrics ? glyph : numHMetrics - 1;
            return U16(hmtxOffset + index * 4);
        }

        private int GlyphStart(int glyph) => longLoca ? (int)U32(locaOffset + glyph * 4) : U16(locaOffset + glyph * 2) * 2;

        private IEnumerable<ushort> Components(int glyph)
        {
            int start = GlyphStart(glyph);
            int end = GlyphStart(glyph + 1);
            if (end - start < 10 || I16(glyfOffset + start) >= 0)
            {
                yield break;
            }

            int position = glyfOffset + start + 10;
            while (true)
            {
                int flags = U16(position);
                yield return (ushort)U16(position + 2);
                position += 4 + ((flags & 1) != 0 ? 4 : 2);
                if ((flags & 0x08) != 0)
                {
                    position += 2;
                }
                else if ((flags & 0x40) != 0)
                {
                    position += 4;
                }
                else if ((flags & 0x80) != 0)
                {
                    position += 8;
                }

                if ((flags & 0x20) == 0)
                {
                    yield break;
                }
            }
        }

        /// <summary>A valid TrueType font in which only the given glyphs (and glyph 0) keep their outlines.</summary>
        public byte[] Subset(IEnumerable<ushort> used)
        {
            var keep = new HashSet<ushort> { 0 };
            var pending = new Stack<ushort>();
            foreach (ushort g in used)
            {
                if (g < NumGlyphs && keep.Add(g))
                {
                    pending.Push(g);
                }
            }

            pending.Push(0);
            while (pending.Count > 0)
            {
                foreach (ushort component in Components(pending.Pop()))
                {
                    if (component < NumGlyphs && keep.Add(component))
                    {
                        pending.Push(component);
                    }
                }
            }

            using var glyf = new MemoryStream();
            var loca = new byte[(NumGlyphs + 1) * 4];
            for (int g = 0; g < NumGlyphs; g++)
            {
                WriteU32(loca, g * 4, (uint)glyf.Length);
                if (keep.Contains((ushort)g))
                {
                    int start = GlyphStart(g);
                    int length = GlyphStart(g + 1) - start;
                    if (length > 0)
                    {
                        glyf.Write(data, glyfOffset + start, length);
                        while (glyf.Length % 4 != 0)
                        {
                            glyf.WriteByte(0);
                        }
                    }
                }
            }

            WriteU32(loca, NumGlyphs * 4, (uint)glyf.Length);

            var output = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (string tag in new[] { "head", "hhea", "maxp", "hmtx", "cvt ", "fpgm", "prep" })
            {
                if (tables.TryGetValue(tag, out var table))
                {
                    var copy = new byte[table.Length];
                    Array.Copy(data, table.Offset, copy, 0, table.Length);
                    output[tag] = copy;
                }
            }

            output["head"][50] = 0;
            output["head"][51] = 1;
            for (int i = 8; i < 12; i++)
            {
                output["head"][i] = 0;
            }

            output["loca"] = loca;
            output["glyf"] = glyf.ToArray();
            return Assemble(output);
        }

        private static void WriteU32(byte[] target, int offset, uint value)
        {
            target[offset] = (byte)(value >> 24);
            target[offset + 1] = (byte)(value >> 16);
            target[offset + 2] = (byte)(value >> 8);
            target[offset + 3] = (byte)value;
        }

        private static uint Checksum(byte[] bytes)
        {
            uint sum = 0;
            for (int i = 0; i < bytes.Length; i += 4)
            {
                uint word = 0;
                for (int k = 0; k < 4; k++)
                {
                    word = (word << 8) | (i + k < bytes.Length ? bytes[i + k] : (byte)0);
                }

                sum += word;
            }

            return sum;
        }

        private static byte[] Assemble(SortedDictionary<string, byte[]> tables)
        {
            int count = tables.Count;
            int entrySelector = 0;
            while ((1 << (entrySelector + 1)) <= count)
            {
                entrySelector++;
            }

            int searchRange = (1 << entrySelector) * 16;
            int headerLength = 12 + count * 16;
            using var stream = new MemoryStream();
            var header = new byte[headerLength];
            WriteU32(header, 0, 0x00010000);
            header[4] = (byte)(count >> 8);
            header[5] = (byte)count;
            header[6] = (byte)(searchRange >> 8);
            header[7] = (byte)searchRange;
            header[8] = (byte)(entrySelector >> 8);
            header[9] = (byte)entrySelector;
            int rangeShift = count * 16 - searchRange;
            header[10] = (byte)(rangeShift >> 8);
            header[11] = (byte)rangeShift;
            stream.Write(header, 0, headerLength);
            int position = headerLength;
            int record = 12;
            int headOffset = 0;
            foreach (KeyValuePair<string, byte[]> table in tables)
            {
                byte[] bytes = table.Value;
                for (int i = 0; i < 4; i++)
                {
                    header[record + i] = (byte)table.Key[i];
                }

                WriteU32(header, record + 4, Checksum(bytes));
                WriteU32(header, record + 8, (uint)position);
                WriteU32(header, record + 12, (uint)bytes.Length);
                if (table.Key == "head")
                {
                    headOffset = position;
                }

                stream.Write(bytes, 0, bytes.Length);
                int padding = (4 - bytes.Length % 4) % 4;
                for (int i = 0; i < padding; i++)
                {
                    stream.WriteByte(0);
                }

                position += bytes.Length + padding;
                record += 16;
            }

            byte[] result = stream.ToArray();
            Array.Copy(header, 0, result, 0, headerLength);
            uint adjustment = 0xB1B0AFBA - Checksum(result);
            WriteU32(result, headOffset + 8, adjustment);
            return result;
        }
    }
}
