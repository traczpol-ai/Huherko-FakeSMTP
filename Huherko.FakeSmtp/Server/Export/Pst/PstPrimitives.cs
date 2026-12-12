using System;
using System.IO;

namespace Huherko.FakeSmtp.Server.Export.Pst
{
    /// <summary>Little-endian byte builder used by all PST structures.</summary>
    internal sealed class LeWriter
    {
        private readonly MemoryStream stream = new();

        public int Length => (int)stream.Length;

        public LeWriter U8(int value)
        {
            stream.WriteByte((byte)value);
            return this;
        }

        public LeWriter U16(int value) => Bytes(new[] { (byte)value, (byte)(value >> 8) });

        public LeWriter U32(uint value) => Bytes(new[] { (byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24) });

        public LeWriter U64(ulong value) => U32((uint)value).U32((uint)(value >> 32));

        public LeWriter I64(long value) => U64(unchecked((ulong)value));

        public LeWriter Bytes(byte[] bytes)
        {
            stream.Write(bytes, 0, bytes.Length);
            return this;
        }

        public LeWriter Zeros(int count) => Bytes(new byte[count]);

        public byte[] ToArray() => stream.ToArray();
    }

    internal static class PstCodec
    {
        private static readonly uint[] CrcTable = BuildTable();

        private static uint[] BuildTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320u : c >> 1;
                }

                table[i] = c;
            }

            return table;
        }

        /// <summary>The CRC of [MS-PST]: CRC-32 polynomial with a zero start value and no final inversion.</summary>
        public static uint Crc32(byte[] data, int offset, int count)
        {
            uint crc = 0;
            for (int i = offset; i < offset + count; i++)
            {
                crc = CrcTable[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            }

            return crc;
        }

        public static ushort Signature(ulong ib, ulong bid)
        {
            uint v = (uint)((ib ^ bid) & 0xFFFFFFFF);
            return (ushort)((v & 0xFFFF) ^ (v >> 16));
        }

        /// <summary>FILETIME: 100 ns ticks since 1601-01-01 UTC.</summary>
        public static long FileTime(DateTime value)
        {
            DateTime utc = value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime();
            return (utc - new DateTime(1601, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Ticks;
        }

        public static int Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;

        public static long Align(long value, long alignment) => (value + alignment - 1) / alignment * alignment;

        public static uint Nid(int type, int index) => (uint)((index << 5) | type);
    }

    internal static class PstNidType
    {
        public const int Hid = 0;
        public const int Internal = 1;
        public const int NormalFolder = 2;
        public const int NormalMessage = 4;
        public const int Attachment = 5;
        public const int HierarchyTable = 0x0D;
        public const int ContentsTable = 0x0E;
        public const int AssocContentsTable = 0x0F;
        public const int AttachmentTable = 0x11;
        public const int RecipientTable = 0x12;
        public const int Ltp = 0x1F;
    }

    internal enum PstType : ushort
    {
        Integer16 = 0x0002,
        Integer32 = 0x0003,
        Error = 0x000A,
        Boolean = 0x000B,
        Integer64 = 0x0014,
        String = 0x001F,
        Time = 0x0040,
        Binary = 0x0102,
    }

    internal sealed class PstProperty
    {
        public PstProperty(ushort id, PstType type, object value)
        {
            Id = id;
            Type = type;
            Value = value;
        }

        public ushort Id { get; }

        public PstType Type { get; }

        public object Value { get; }
    }
}
