using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Huherko.FakeSmtp.Server.Export.Pst
{
    /// <summary>A node of the node database: its data blocks and its sub-nodes.</summary>
    internal sealed class PstNode
    {
        private int bigCounter;

        public PstNode(uint nid, uint parent = 0)
        {
            Nid = nid;
            Parent = parent;
        }

        public uint Nid { get; }

        public uint Parent { get; }

        public List<byte[]> Blocks { get; set; } = new();

        public SortedDictionary<uint, PstNode> Subnodes { get; } = new();

        public uint NewSubnodeId() => PstCodec.Nid(PstNidType.Ltp, 0x100 + ++bigCounter);
    }

    /// <summary>Heap-on-node: allocations laid out over one or more blocks of at most 8176 bytes.</summary>
    internal sealed class PstHeap
    {
        public const int BlockMax = 8176;
        private readonly byte clientSignature;
        private readonly List<List<byte[]>> blocks = new() { new List<byte[]>() };
        private readonly List<int> payload = new() { 0 };

        public PstHeap(byte clientSignature)
        {
            this.clientSignature = clientSignature;
        }

        public uint UserRoot { get; set; }

        private static int HeaderSize(int block) => block == 0 ? 12 : (block >= 8 && (block - 8) % 128 == 0 ? 66 : 2);

        private static int Cost(int block, int allocations, int bytes) => HeaderSize(block) + bytes + 4 + 2 * (allocations + 1);

        public uint Alloc(byte[] data)
        {
            if (data.Length == 0)
            {
                throw new ArgumentException("Empty heap allocation.", nameof(data));
            }

            int bi = blocks.Count - 1;
            if (Cost(bi, blocks[bi].Count + 1, payload[bi] + data.Length + 1) > BlockMax)
            {
                blocks.Add(new List<byte[]>());
                payload.Add(0);
                bi++;
                if (Cost(bi, 1, data.Length + 1) > BlockMax)
                {
                    throw new InvalidOperationException("A value is too large for a heap block.");
                }
            }

            blocks[bi].Add(data);
            payload[bi] += data.Length;
            return (uint)((bi << 16) | (blocks[bi].Count << 5));
        }

        public List<byte[]> Build()
        {
            var result = new List<byte[]>();
            for (int bi = 0; bi < blocks.Count; bi++)
            {
                int header = HeaderSize(bi);
                var body = new MemoryStream();
                var offsets = new List<int> { header };
                foreach (byte[] allocation in blocks[bi])
                {
                    body.Write(allocation, 0, allocation.Length);
                    offsets.Add(header + (int)body.Length);
                }

                if (body.Length % 2 == 1)
                {
                    body.WriteByte(0);
                }

                int pageMap = header + (int)body.Length;
                var w = new LeWriter();
                if (bi == 0)
                {
                    w.U16(pageMap).U8(0xEC).U8(clientSignature).U32(UserRoot).U32(0xFFFFFFFF);
                }
                else if (header == 66)
                {
                    w.U16(pageMap).Bytes(Enumerable.Repeat((byte)0xFF, 64).ToArray());
                }
                else
                {
                    w.U16(pageMap);
                }

                w.Bytes(body.ToArray()).U16(blocks[bi].Count).U16(0);
                foreach (int offset in offsets)
                {
                    w.U16(offset);
                }

                byte[] block = w.ToArray();
                if (block.Length > BlockMax)
                {
                    throw new InvalidOperationException("A heap block grew beyond its limit.");
                }

                result.Add(block);
            }

            return result;
        }
    }

    internal static class PstLtp
    {
        public const int MaxHeapValue = 3580;

        public static List<byte[]> SplitBlocks(byte[] raw)
        {
            var blocks = new List<byte[]>();
            for (int i = 0; i < raw.Length; i += PstHeap.BlockMax)
            {
                int count = Math.Min(PstHeap.BlockMax, raw.Length - i);
                var part = new byte[count];
                Array.Copy(raw, i, part, 0, count);
                blocks.Add(part);
            }

            if (blocks.Count == 0)
            {
                blocks.Add(Array.Empty<byte>());
            }

            return blocks;
        }

        private static byte[] Key(uint key, int size) => size == 2 ? new LeWriter().U16((int)key).ToArray() : new LeWriter().U32(key).ToArray();

        /// <summary>Builds a B-tree-on-heap from records sorted by key and returns the HID of its header.</summary>
        public static uint BuildBth(PstHeap heap, int keySize, int dataSize, List<KeyValuePair<uint, byte[]>> records)
        {
            records = records.OrderBy(r => r.Key).ToList();
            int recordSize = keySize + dataSize;
            if (records.Count == 0)
            {
                return heap.Alloc(new LeWriter().U8(0xB5).U8(keySize).U8(dataSize).U8(0).U32(0).ToArray());
            }

            int perLeaf = Math.Max(1, Math.Min(1000, (PstHeap.BlockMax - 64) / recordSize));
            byte[] Leaf(List<KeyValuePair<uint, byte[]>> chunk)
            {
                var w = new LeWriter();
                foreach (var r in chunk)
                {
                    w.Bytes(Key(r.Key, keySize)).Bytes(r.Value);
                }

                return w.ToArray();
            }

            int levels = 0;
            uint root;
            if (records.Count <= perLeaf)
            {
                root = heap.Alloc(Leaf(records));
            }
            else
            {
                var level = new List<KeyValuePair<uint, uint>>();
                for (int i = 0; i < records.Count; i += perLeaf)
                {
                    List<KeyValuePair<uint, byte[]>> chunk = records.Skip(i).Take(perLeaf).ToList();
                    level.Add(new KeyValuePair<uint, uint>(chunk[0].Key, heap.Alloc(Leaf(chunk))));
                }

                int perIndex = Math.Max(2, Math.Min(1000, (PstHeap.BlockMax - 64) / (keySize + 4)));
                while (level.Count > 1)
                {
                    var next = new List<KeyValuePair<uint, uint>>();
                    for (int i = 0; i < level.Count; i += perIndex)
                    {
                        List<KeyValuePair<uint, uint>> chunk = level.Skip(i).Take(perIndex).ToList();
                        var w = new LeWriter();
                        foreach (var entry in chunk)
                        {
                            w.Bytes(Key(entry.Key, keySize)).U32(entry.Value);
                        }

                        next.Add(new KeyValuePair<uint, uint>(chunk[0].Key, heap.Alloc(w.ToArray())));
                    }

                    level = next;
                    levels++;
                }

                root = level[0].Value;
            }

            return heap.Alloc(new LeWriter().U8(0xB5).U8(keySize).U8(dataSize).U8(levels).U32(root).ToArray());
        }

        private static byte[] ValueBytes(PstType type, object value)
        {
            if (type == PstType.String)
            {
                return Encoding.Unicode.GetBytes((string)value ?? string.Empty);
            }

            return (byte[])value ?? Array.Empty<byte>();
        }

        /// <summary>Encodes a property value: inline for 4-byte types, a heap item up to 3580 bytes, otherwise a sub-node.</summary>
        private static uint EncodeValue(PstNode node, PstHeap heap, PstType type, object value)
        {
            switch (type)
            {
                case PstType.Integer16:
                    return (uint)(ushort)Convert.ToInt16(value, System.Globalization.CultureInfo.InvariantCulture);
                case PstType.Integer32:
                case PstType.Error:
                    return unchecked((uint)Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture));
                case PstType.Boolean:
                    return (bool)value ? 1u : 0u;
                case PstType.Integer64:
                case PstType.Time:
                    return heap.Alloc(new LeWriter().I64((long)value).ToArray());
            }

            byte[] raw = ValueBytes(type, value);
            if (raw.Length == 0)
            {
                return 0;
            }

            if (raw.Length <= MaxHeapValue)
            {
                return heap.Alloc(raw);
            }

            var sub = new PstNode(node.NewSubnodeId()) { Blocks = SplitBlocks(raw) };
            node.Subnodes[sub.Nid] = sub;
            return sub.Nid;
        }

        /// <summary>Builds a property context (a heap whose root is a BTH of property id, type and value).</summary>
        public static void BuildPropertyContext(PstNode node, IEnumerable<PstProperty> properties)
        {
            var heap = new PstHeap(0xBC);
            var records = new List<KeyValuePair<uint, byte[]>>();
            foreach (PstProperty p in properties.OrderBy(p => p.Id))
            {
                uint value = EncodeValue(node, heap, p.Type, p.Value);
                records.Add(new KeyValuePair<uint, byte[]>(p.Id, new LeWriter().U16((int)p.Type).U32(value).ToArray()));
            }

            heap.UserRoot = BuildBth(heap, 2, 6, records);
            node.Blocks = heap.Build();
        }

        private static int CellSize(PstType type) => type switch
        {
            PstType.Integer16 => 2,
            PstType.Boolean => 1,
            PstType.Integer64 or PstType.Time => 8,
            _ => 4,
        };

        /// <summary>Builds a table context. The row id (0x67F2) and row version (0x67F3) columns are added; every row is (row id, values by property id).</summary>
        public static void BuildTableContext(PstNode node, IReadOnlyList<(ushort Id, PstType Type)> columns, IReadOnlyList<(uint RowId, Dictionary<ushort, object> Values)> rows)
        {
            var heap = new PstHeap(0x7C);
            var all = new List<(ushort Id, PstType Type)> { (0x67F2, PstType.Integer32), (0x67F3, PstType.Integer32) };
            all.AddRange(columns.Where(c => c.Id != 0x67F2 && c.Id != 0x67F3).OrderBy(c => ((uint)c.Id << 16) | (uint)c.Type));

            var layout = new Dictionary<ushort, int>();
            var ends = new List<int>();
            int offset = 0;
            foreach (Func<int, bool> group in new Func<int, bool>[] { s => s >= 4, s => s == 2, s => s == 1 })
            {
                foreach (var c in all)
                {
                    int size = CellSize(c.Type);
                    if (group(size))
                    {
                        layout[c.Id] = offset;
                        offset += size;
                    }
                }

                ends.Add(offset);
            }

            int cebOffset = offset;
            int rowSize = offset + (all.Count + 7) / 8;
            int perBlock = PstHeap.BlockMax / rowSize;

            var index = new List<KeyValuePair<uint, byte[]>>();
            var matrixBlocks = new List<byte[]>();
            var current = new MemoryStream();
            int inBlock = 0;
            for (int rowIndex = 0; rowIndex < rows.Count; rowIndex++)
            {
                var row = new byte[rowSize];
                Array.Copy(BitConverter.GetBytes(rows[rowIndex].RowId), 0, row, 0, 4);
                row[cebOffset] |= 0xC0;
                for (int ci = 2; ci < all.Count; ci++)
                {
                    var column = all[ci];
                    if (!rows[rowIndex].Values.TryGetValue(column.Id, out object value) || value == null)
                    {
                        continue;
                    }

                    int p = layout[column.Id];
                    switch (column.Type)
                    {
                        case PstType.Integer16:
                            Array.Copy(BitConverter.GetBytes(Convert.ToInt16(value, System.Globalization.CultureInfo.InvariantCulture)), 0, row, p, 2);
                            break;
                        case PstType.Integer32:
                        case PstType.Error:
                            Array.Copy(BitConverter.GetBytes(unchecked((uint)Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture))), 0, row, p, 4);
                            break;
                        case PstType.Boolean:
                            row[p] = (byte)((bool)value ? 1 : 0);
                            break;
                        case PstType.Integer64:
                        case PstType.Time:
                            Array.Copy(BitConverter.GetBytes((long)value), 0, row, p, 8);
                            break;
                        default:
                            Array.Copy(BitConverter.GetBytes(EncodeValue(node, heap, column.Type, value)), 0, row, p, 4);
                            break;
                    }

                    row[cebOffset + ci / 8] |= (byte)(0x80 >> (ci % 8));
                }

                if (inBlock == perBlock)
                {
                    matrixBlocks.Add(current.ToArray());
                    current = new MemoryStream();
                    inBlock = 0;
                }

                current.Write(row, 0, row.Length);
                inBlock++;
                index.Add(new KeyValuePair<uint, byte[]>(rows[rowIndex].RowId, BitConverter.GetBytes((uint)rowIndex)));
            }

            if (rows.Count > 0)
            {
                matrixBlocks.Add(current.ToArray());
            }

            uint indexHid = BuildBth(heap, 4, 4, index);
            uint rowsNid = 0;
            if (matrixBlocks.Count > 0)
            {
                var sub = new PstNode(node.NewSubnodeId()) { Blocks = matrixBlocks };
                node.Subnodes[sub.Nid] = sub;
                rowsNid = sub.Nid;
            }

            var info = new LeWriter().U8(0x7C).U8(all.Count).U16(ends[0]).U16(ends[1]).U16(ends[2]).U16(rowSize).U32(indexHid).U32(rowsNid).U32(0);
            foreach (var c in all)
            {
                info.U16((int)c.Type).U16(c.Id).U16(layout[c.Id]).U8(CellSize(c.Type)).U8(all.IndexOf(c));
            }

            heap.UserRoot = heap.Alloc(info.ToArray());
            node.Blocks = heap.Build();
        }
    }
}
