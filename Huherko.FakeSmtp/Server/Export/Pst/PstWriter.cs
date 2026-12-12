using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Huherko.FakeSmtp.Server.Export.Pst
{
    /// <summary>
    /// Node database layer of a Unicode PST ([MS-PST] 2.2): header, allocation maps, 512-byte B-tree pages, 64-byte aligned blocks.
    /// Nodes are written as soon as they are complete so memory stays flat; only the block and node indexes are kept.
    /// </summary>
    internal sealed class PstWriter : IDisposable
    {
        private const long AmapFirst = 0x4400;
        private const long AmapStride = 0x3E000;
        private const int BlockMax = PstHeap.BlockMax;

        private readonly FileStream file;
        private readonly List<byte[]> bitmaps = new();
        private readonly List<(ulong Bid, long Ib, int Cb)> blockIndex = new();
        private readonly SortedDictionary<uint, (ulong Data, ulong Sub, uint Parent)> nodeIndex = new();
        private readonly Dictionary<int, int> maxNidIndex = new();
        private long pointer = 0x4800;
        private ulong nextBlockIndex = 1;
        private ulong nextPageIndex = 1;
        private bool finished;

        public PstWriter(FileStream file)
        {
            this.file = file;
            file.SetLength(0x4800);
        }

        /// <summary>The end of the area written so far (the file grows to a whole allocation map range when it is finished).</summary>
        public long Position => pointer;

        public void Dispose()
        {
            if (!finished)
            {
                file.Dispose();
            }
        }

        private static long? ReservedEnd(long ib, long size)
        {
            long end = ib + size;
            long k = Math.Max(0, (ib - AmapFirst) / AmapStride);
            for (long kk = k; kk <= k + 1; kk++)
            {
                long a = AmapFirst + kk * AmapStride;
                var slots = new List<(long Start, long End)> { (a, a + 512) };
                if (kk % 8 == 0)
                {
                    slots.Add((a + 512, a + 1024));
                }

                foreach (var slot in slots)
                {
                    if (ib < slot.End && end > slot.Start)
                    {
                        return slot.End;
                    }
                }
            }

            return null;
        }

        private byte[] MapFor(long k)
        {
            while (bitmaps.Count <= k)
            {
                bitmaps.Add(new byte[496]);
            }

            return bitmaps[(int)k];
        }

        private void Mark(long ib, long size)
        {
            for (long slot = ib / 64; slot < (ib + size + 63) / 64; slot++)
            {
                long position = slot * 64;
                if (position < AmapFirst)
                {
                    continue;
                }

                long k = (position - AmapFirst) / AmapStride;
                long bit = (position - AmapFirst - k * AmapStride) / 64;
                MapFor(k)[bit / 8] |= (byte)(1 << (int)(bit % 8));
            }
        }

        private long Place(int size, int alignment)
        {
            long ib = PstCodec.Align(pointer, alignment);
            while (true)
            {
                long? end = ReservedEnd(ib, size);
                if (end == null)
                {
                    break;
                }

                ib = PstCodec.Align(end.Value, alignment);
            }

            pointer = ib + size;
            Mark(ib, size);
            return ib;
        }

        private ulong NewBid(bool isInternal)
        {
            ulong bid = (nextBlockIndex << 2) | (isInternal ? 2UL : 0UL);
            nextBlockIndex++;
            return bid;
        }

        private ulong WriteBlock(byte[] data, bool isInternal = false)
        {
            if (data.Length > BlockMax)
            {
                throw new InvalidOperationException("A block is larger than the format allows.");
            }

            ulong bid = NewBid(isInternal);
            int size = PstCodec.Align(data.Length + 16, 64);
            long ib = Place(size, 64);
            var buffer = new byte[size];
            Array.Copy(data, buffer, data.Length);
            byte[] trailer = new LeWriter().U16(data.Length).U16(PstCodec.Signature((ulong)ib, bid)).U32(PstCodec.Crc32(data, 0, data.Length)).U64(bid).ToArray();
            Array.Copy(trailer, 0, buffer, size - 16, 16);
            file.Position = ib;
            file.Write(buffer, 0, buffer.Length);
            blockIndex.Add((bid, ib, data.Length));
            return bid;
        }

        private ulong WriteDataTree(List<byte[]> blocks)
        {
            if (blocks.Count == 1)
            {
                return WriteBlock(blocks[0]);
            }

            List<ulong> bids = blocks.Select(b => WriteBlock(b)).ToList();
            uint total = (uint)blocks.Sum(b => (long)b.Length);
            byte[] Extended(int level, IEnumerable<ulong> children, uint length)
            {
                var list = children.ToList();
                var w = new LeWriter().U8(1).U8(level).U16(list.Count).U32(length);
                foreach (ulong child in list)
                {
                    w.U64(child);
                }

                return w.ToArray();
            }

            if (bids.Count <= 1021)
            {
                return WriteBlock(Extended(1, bids, total), true);
            }

            var second = new List<ulong>();
            for (int i = 0; i < bids.Count; i += 1021)
            {
                int count = Math.Min(1021, bids.Count - i);
                uint length = (uint)blocks.Skip(i).Take(count).Sum(b => (long)b.Length);
                second.Add(WriteBlock(Extended(1, bids.Skip(i).Take(count), length), true));
            }

            return WriteBlock(Extended(2, second, total), true);
        }

        private ulong WriteSubnodes(PstNode node)
        {
            if (node.Subnodes.Count == 0)
            {
                return 0;
            }

            if (node.Subnodes.Count > 340)
            {
                throw new InvalidOperationException("Too many sub-nodes in one node.");
            }

            var w = new LeWriter().U8(2).U8(0).U16(node.Subnodes.Count).U32(0);
            foreach (var sub in node.Subnodes)
            {
                ulong data = WriteDataTree(sub.Value.Blocks);
                ulong subs = WriteSubnodes(sub.Value);
                w.U64(sub.Key).U64(data).U64(subs);
            }

            return WriteBlock(w.ToArray(), true);
        }

        public void WriteNode(PstNode node)
        {
            ulong data = WriteDataTree(node.Blocks);
            ulong subs = WriteSubnodes(node);
            nodeIndex[node.Nid] = (data, subs, node.Parent);
            int type = (int)(node.Nid & 0x1F);
            int index = (int)(node.Nid >> 5);
            maxNidIndex[type] = Math.Max(maxNidIndex.TryGetValue(type, out int existing) ? existing : 0, index);
        }

        private (ulong Bid, long Ib) WritePage(byte pageType, byte[] entries, int count, int entrySize, int level)
        {
            var data = new byte[496];
            Array.Copy(entries, data, entries.Length);
            byte[] tail = new LeWriter().U8(count).U8(488 / entrySize).U8(entrySize).U8(level).U32(0).ToArray();
            Array.Copy(tail, 0, data, 488, 8);
            ulong bid = (nextPageIndex << 2) | 2;
            nextPageIndex++;
            long ib = Place(512, 512);
            byte[] trailer = new LeWriter().U8(pageType).U8(pageType).U16(PstCodec.Signature((ulong)ib, bid)).U32(PstCodec.Crc32(data, 0, 496)).U64(bid).ToArray();
            file.Position = ib;
            file.Write(data, 0, 496);
            file.Write(trailer, 0, 16);
            return (bid, ib);
        }

        private (ulong Bid, long Ib) WriteBTree(byte pageType, List<(ulong Key, byte[] Entry)> leaves, int leafSize)
        {
            if (leaves.Count == 0)
            {
                return WritePage(pageType, Array.Empty<byte>(), 0, leafSize, 0);
            }

            int perLeaf = 488 / leafSize;
            var level = new List<(ulong Key, ulong Bid, long Ib)>();
            for (int i = 0; i < leaves.Count; i += perLeaf)
            {
                List<(ulong Key, byte[] Entry)> chunk = leaves.Skip(i).Take(perLeaf).ToList();
                var page = WritePage(pageType, chunk.SelectMany(c => c.Entry).ToArray(), chunk.Count, leafSize, 0);
                level.Add((chunk[0].Key, page.Bid, page.Ib));
            }

            int depth = 1;
            while (level.Count > 1)
            {
                var next = new List<(ulong Key, ulong Bid, long Ib)>();
                for (int i = 0; i < level.Count; i += 20)
                {
                    var chunk = level.Skip(i).Take(20).ToList();
                    var w = new LeWriter();
                    foreach (var entry in chunk)
                    {
                        w.U64(entry.Key).U64(entry.Bid).I64(entry.Ib);
                    }

                    var page = WritePage(pageType, w.ToArray(), chunk.Count, 24, depth);
                    next.Add((chunk[0].Key, page.Bid, page.Ib));
                }

                level = next;
                depth++;
            }

            return (level[0].Bid, level[0].Ib);
        }

        private void WriteRawPage(long ib, byte pageType, byte[] content)
        {
            var data = new byte[496];
            Array.Copy(content, data, content.Length);
            byte[] trailer = new LeWriter().U8(pageType).U8(pageType).U16(PstCodec.Signature((ulong)ib, (ulong)ib)).U32(PstCodec.Crc32(data, 0, 496)).U64((ulong)ib).ToArray();
            file.Position = ib;
            file.Write(data, 0, 496);
            file.Write(trailer, 0, 16);
        }

        public void Finish()
        {
            var nodes = nodeIndex.Select(n => ((ulong)n.Key, new LeWriter().U64(n.Key).U64(n.Value.Data).U64(n.Value.Sub).U32(n.Value.Parent).U32(0).ToArray())).ToList();
            var nodeRoot = WriteBTree(0x81, nodes, 32);
            var blocks = blockIndex.OrderBy(b => b.Bid).Select(b => (b.Bid, new LeWriter().U64(b.Bid).I64(b.Ib).U16(b.Cb).U16(2).U32(0).ToArray())).ToList();
            var blockRoot = WriteBTree(0x80, blocks, 24);

            long usedEnd = pointer;
            long k = Math.Max(1, (usedEnd - AmapFirst + AmapStride - 1) / AmapStride);
            long eof = AmapFirst + k * AmapStride;
            MapFor(k - 1);
            for (long i = 0; i < k; i++)
            {
                long a = AmapFirst + i * AmapStride;
                Mark(a, 512);
                if (i % 8 == 0)
                {
                    Mark(a + 512, 512);
                }
            }

            long free = 0;
            for (int i = 0; i < k; i++)
            {
                free += bitmaps[i].Sum(b => 8 - PopCount(b)) * 64L;
            }

            // The density list is one page: it names at most 119 allocation maps, so only maps that still have free space are listed.
            var listed = new List<uint>();
            for (int i = 0; i < k && listed.Count < 119; i++)
            {
                long freeSlots = bitmaps[i].Sum(b => 8 - PopCount(b)) * 64L / 512;
                if (freeSlots > 0 || i == k - 1)
                {
                    listed.Add((uint)((Math.Min(freeSlots, 4095) << 20) | (uint)i));
                }
            }

            var density = new LeWriter().U8(0).U8(listed.Count).U16(0).U32((uint)(k - 1));
            foreach (uint entry in listed)
            {
                density.U32(entry);
            }

            for (long i = 0; i < k; i++)
            {
                long a = AmapFirst + i * AmapStride;
                WriteRawPage(a, 0x84, bitmaps[(int)i]);
                if (i % 8 == 0)
                {
                    WriteRawPage(a + 512, 0x83, Enumerable.Repeat((byte)0xFF, 496).ToArray());
                }
            }

            WriteRawPage(0x4200, 0x86, density.ToArray());
            if (file.Length < eof)
            {
                file.SetLength(eof);
            }

            var header = new byte[564];
            void Put(int offset, byte[] bytes) => Array.Copy(bytes, 0, header, offset, bytes.Length);
            Put(0, new LeWriter().U32(0x4E444221).ToArray());
            Put(8, new LeWriter().U16(0x4D53).U16(23).U16(19).U8(1).U8(1).ToArray());
            Put(32, new LeWriter().U64(nextPageIndex << 2).ToArray());
            Put(40, new LeWriter().U32(1).ToArray());
            for (int t = 0; t < 32; t++)
            {
                int next = Math.Max(0x400, (maxNidIndex.TryGetValue(t, out int used) ? used : 0) + 1);
                Put(44 + t * 4, new LeWriter().U32((uint)next).ToArray());
            }

            byte[] root = new LeWriter().U32(0).I64(eof).I64(AmapFirst + (k - 1) * AmapStride).I64(free).I64(0)
                .U64(nodeRoot.Bid).I64(nodeRoot.Ib).U64(blockRoot.Bid).I64(blockRoot.Ib).U8(2).U8(0).U16(0).ToArray();
            Put(180, root);
            for (int i = 256; i < 512; i++)
            {
                header[i] = 0xFF;
            }

            header[512] = 0x80;
            header[513] = 0;
            Put(516, new LeWriter().U64(nextBlockIndex << 2).ToArray());
            Put(524, new LeWriter().U32(PstCodec.Crc32(header, 8, 516)).ToArray());
            Put(4, new LeWriter().U32(PstCodec.Crc32(header, 8, 471)).ToArray());
            file.Position = 0;
            file.Write(header, 0, header.Length);
            file.Flush();
            finished = true;
            file.Dispose();
        }

        private static int PopCount(byte value)
        {
            int count = 0;
            for (int v = value; v != 0; v >>= 1)
            {
                count += v & 1;
            }

            return count;
        }
    }
}
