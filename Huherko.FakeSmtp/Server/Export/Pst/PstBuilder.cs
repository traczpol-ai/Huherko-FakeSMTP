using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Huherko.FakeSmtp.Server.Export.Pst
{
    internal sealed class PstAttachment
    {
        public string Name { get; init; }

        public byte[] Data { get; init; }

        public string MimeType { get; init; }

        public string ContentId { get; init; }
    }

    internal sealed class PstMessageData
    {
        public const int MaxAttachments = 300;

        public string Subject { get; init; }

        public string BodyText { get; init; }

        public string BodyHtml { get; init; }

        public string SenderName { get; init; }

        public string SenderEmail { get; init; }

        public List<(string Name, string Email)> To { get; init; } = new();

        public List<(string Name, string Email)> Cc { get; init; } = new();

        public List<(string Name, string Email)> Bcc { get; init; } = new();

        public DateTime? Sent { get; init; }

        public DateTime Received { get; init; }

        public bool IsRead { get; init; }

        public bool IsFlagged { get; init; }

        public string TransportHeaders { get; init; }

        public string MessageId { get; init; }

        public long Size { get; init; }

        public List<PstAttachment> Attachments { get; init; } = new();
    }

    internal sealed class PstFolder
    {
        public string Name { get; init; }

        public uint Nid { get; init; }

        public uint ParentNid { get; init; }

        public List<PstFolder> Children { get; } = new();

        public List<(uint RowId, Dictionary<ushort, object> Values)> Rows { get; } = new();

        public int Unread { get; set; }
    }

    /// <summary>
    /// Messaging layer of a Unicode PST: a message store with "Top of Personal Folders", Deleted Items and the exported folder tree.
    /// Messages are written when added; the folder tables are written by <see cref="Finish"/>.
    /// </summary>
    internal sealed class PstBuilder : IDisposable
    {
        private const uint RootFolderNid = 0x122;
        private readonly PstWriter writer;
        private readonly string storeName;
        private readonly byte[] recordKey = Guid.NewGuid().ToByteArray();
        private readonly Dictionary<string, PstFolder> folders = new(StringComparer.OrdinalIgnoreCase);
        private readonly PstFolder top;
        private readonly PstFolder deleted;
        private int folderIndex = 0x400;
        private int messageIndex = 0x400;

        public PstBuilder(FileStream file, string topName, IEnumerable<string> folderPaths)
        {
            writer = new PstWriter(file);
            storeName = topName;
            top = new PstFolder { Name = topName, Nid = NextFolderNid(), ParentNid = RootFolderNid };
            deleted = new PstFolder { Name = "Deleted Items", Nid = NextFolderNid(), ParentNid = top.Nid };
            top.Children.Add(deleted);
            folders[deleted.Name] = deleted;
            foreach (string path in folderPaths)
            {
                EnsureFolder(path);
            }
        }

        public long Position => writer.Position;

        public int MessageCount { get; private set; }

        private uint NextFolderNid() => PstCodec.Nid(PstNidType.NormalFolder, ++folderIndex);

        private PstFolder EnsureFolder(string path)
        {
            string[] parts = (path ?? string.Empty).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).Where(p => p.Length > 0).ToArray();
            if (parts.Length == 0)
            {
                parts = new[] { "Inbox" };
            }

            PstFolder parent = top;
            string key = string.Empty;
            foreach (string part in parts)
            {
                key = key.Length == 0 ? part : key + "/" + part;
                if (!folders.TryGetValue(key, out PstFolder folder))
                {
                    folder = new PstFolder { Name = part, Nid = NextFolderNid(), ParentNid = parent.Nid };
                    parent.Children.Add(folder);
                    folders[key] = folder;
                }

                parent = folder;
            }

            return parent;
        }

        public void Dispose() => writer.Dispose();

        private static string Names(IEnumerable<(string Name, string Email)> list) => string.Join("; ", list.Select(r => string.IsNullOrEmpty(r.Name) ? r.Email : r.Name));

        public void AddMessage(string folderPath, PstMessageData message)
        {
            PstFolder folder = EnsureFolder(folderPath);
            uint nid = PstCodec.Nid(PstNidType.NormalMessage, ++messageIndex);
            long received = PstCodec.FileTime(message.Received);
            long sent = message.Sent.HasValue ? PstCodec.FileTime(message.Sent.Value) : received;
            string subject = message.Subject ?? string.Empty;
            string senderName = string.IsNullOrEmpty(message.SenderName) ? message.SenderEmail ?? string.Empty : message.SenderName;
            int flags = (message.IsRead ? 1 : 0) | (message.Attachments.Count > 0 ? 0x10 : 0) | 2;
            int size = (int)Math.Min(int.MaxValue, Math.Max(message.Size, 1));
            string displayTo = Names(message.To);
            string displayCc = Names(message.Cc);

            var node = new PstNode(nid, folder.Nid);
            var props = new List<PstProperty>
            {
                new(0x001A, PstType.String, "IPM.Note"), new(0x0037, PstType.String, subject), new(0x0E1D, PstType.String, subject), new(0x0070, PstType.String, subject),
                new(0x0017, PstType.Integer32, 1), new(0x0026, PstType.Integer32, 0), new(0x0036, PstType.Integer32, 0),
                new(0x0039, PstType.Time, sent), new(0x0E06, PstType.Time, received), new(0x3007, PstType.Time, received), new(0x3008, PstType.Time, received),
                new(0x0E07, PstType.Integer32, flags), new(0x0E08, PstType.Integer32, size), new(0x0E17, PstType.Integer32, 0), new(0x0E1B, PstType.Boolean, message.Attachments.Count > 0),
                new(0x0C1A, PstType.String, senderName), new(0x0C1E, PstType.String, "SMTP"), new(0x0C1F, PstType.String, message.SenderEmail ?? string.Empty),
                new(0x0042, PstType.String, senderName), new(0x0064, PstType.String, "SMTP"), new(0x0065, PstType.String, message.SenderEmail ?? string.Empty),
                new(0x0E04, PstType.String, displayTo), new(0x0E03, PstType.String, displayCc), new(0x0E02, PstType.String, Names(message.Bcc)),
                new(0x3FDE, PstType.Integer32, 65001), new(0x1016, PstType.Integer32, string.IsNullOrEmpty(message.BodyHtml) ? 1 : 3),
            };
            if (message.IsFlagged)
            {
                props.Add(new PstProperty(0x1090, PstType.Integer32, 2));
            }

            if (!string.IsNullOrEmpty(message.BodyText))
            {
                props.Add(new PstProperty(0x1000, PstType.String, message.BodyText));
            }

            if (!string.IsNullOrEmpty(message.BodyHtml))
            {
                props.Add(new PstProperty(0x1013, PstType.Binary, System.Text.Encoding.UTF8.GetBytes(message.BodyHtml)));
            }

            if (!string.IsNullOrEmpty(message.MessageId))
            {
                props.Add(new PstProperty(0x1035, PstType.String, message.MessageId));
            }

            if (!string.IsNullOrEmpty(message.TransportHeaders))
            {
                props.Add(new PstProperty(0x007D, PstType.String, message.TransportHeaders));
            }

            PstLtp.BuildPropertyContext(node, props);
            AddRecipients(node, message);
            AddAttachments(node, message);
            writer.WriteNode(node);

            folder.Rows.Add((nid, new Dictionary<ushort, object>
            {
                [0x0017] = 1, [0x001A] = "IPM.Note", [0x0036] = 0, [0x0037] = subject, [0x0039] = sent, [0x0042] = senderName, [0x0E03] = displayCc, [0x0E04] = displayTo,
                [0x0E06] = received, [0x0E07] = flags, [0x0E08] = size, [0x0E17] = 0, [0x0E1B] = message.Attachments.Count > 0, [0x0C1A] = senderName, [0x3007] = received, [0x3008] = received,
            }));
            if (!message.IsRead)
            {
                folder.Unread++;
            }

            MessageCount++;
        }

        private static void AddRecipients(PstNode message, PstMessageData data)
        {
            var table = new PstNode(PstCodec.Nid(PstNidType.RecipientTable, 0x34));
            var rows = new List<(uint, Dictionary<ushort, object>)>();
            uint i = 0;
            foreach ((int type, List<(string Name, string Email)> list) in new[] { (1, data.To), (2, data.Cc), (3, data.Bcc) })
            {
                foreach (var recipient in list)
                {
                    rows.Add((i, new Dictionary<ushort, object>
                    {
                        [0x0C15] = type, [0x0E0F] = true, [0x0FFE] = 6, [0x3000] = (int)i, [0x3001] = string.IsNullOrEmpty(recipient.Name) ? recipient.Email : recipient.Name,
                        [0x3002] = "SMTP", [0x3003] = recipient.Email, [0x39FE] = recipient.Email, [0x3900] = 0, [0x3A40] = true,
                    }));
                    i++;
                }
            }

            PstLtp.BuildTableContext(table, new (ushort, PstType)[]
            {
                (0x0C15, PstType.Integer32), (0x0E0F, PstType.Boolean), (0x0FFE, PstType.Integer32), (0x3000, PstType.Integer32), (0x3001, PstType.String), (0x3002, PstType.String),
                (0x3003, PstType.String), (0x39FE, PstType.String), (0x3900, PstType.Integer32), (0x3A40, PstType.Boolean),
            }, rows);
            message.Subnodes[table.Nid] = table;
        }

        private static void AddAttachments(PstNode message, PstMessageData data)
        {
            if (data.Attachments.Count == 0)
            {
                return;
            }

            var table = new PstNode(PstCodec.Nid(PstNidType.AttachmentTable, 0x33));
            var rows = new List<(uint, Dictionary<ushort, object>)>();
            int k = 0;
            foreach (PstAttachment attachment in data.Attachments.Take(PstMessageData.MaxAttachments))
            {
                uint nid = PstCodec.Nid(PstNidType.Attachment, 0x400 + k++);
                string name = string.IsNullOrEmpty(attachment.Name) ? "attachment" : attachment.Name;
                var node = new PstNode(nid);
                var props = new List<PstProperty>
                {
                    new(0x0E20, PstType.Integer32, attachment.Data.Length), new(0x3701, PstType.Binary, attachment.Data), new(0x3704, PstType.String, name), new(0x3705, PstType.Integer32, 1),
                    new(0x3707, PstType.String, name), new(0x370B, PstType.Integer32, -1), new(0x370E, PstType.String, attachment.MimeType ?? "application/octet-stream"),
                    new(0x3001, PstType.String, name), new(0x0FFE, PstType.Integer32, 7), new(0x7FFD, PstType.Integer32, string.IsNullOrEmpty(attachment.ContentId) ? 0 : 4),
                };
                string extension = Path.GetExtension(name);
                if (!string.IsNullOrEmpty(extension))
                {
                    props.Add(new PstProperty(0x3703, PstType.String, extension));
                }

                if (!string.IsNullOrEmpty(attachment.ContentId))
                {
                    props.Add(new PstProperty(0x3712, PstType.String, attachment.ContentId));
                }

                PstLtp.BuildPropertyContext(node, props);
                message.Subnodes[nid] = node;
                rows.Add((nid, new Dictionary<ushort, object> { [0x0E20] = attachment.Data.Length, [0x3704] = name, [0x3705] = 1, [0x3707] = name, [0x370B] = -1 }));
            }

            PstLtp.BuildTableContext(table, new (ushort, PstType)[]
            {
                (0x0E20, PstType.Integer32), (0x3704, PstType.String), (0x3705, PstType.Integer32), (0x3707, PstType.String), (0x370B, PstType.Integer32),
            }, rows);
            message.Subnodes[table.Nid] = table;
        }

        private static readonly (ushort, PstType)[] HierarchyColumns =
        {
            (0x3001, PstType.String), (0x3602, PstType.Integer32), (0x3603, PstType.Integer32), (0x360A, PstType.Boolean), (0x3613, PstType.String),
        };

        private static readonly (ushort, PstType)[] ContentsColumns =
        {
            (0x0017, PstType.Integer32), (0x001A, PstType.String), (0x0036, PstType.Integer32), (0x0037, PstType.String), (0x0039, PstType.Time), (0x0042, PstType.String),
            (0x0E03, PstType.String), (0x0E04, PstType.String), (0x0E06, PstType.Time), (0x0E07, PstType.Integer32), (0x0E08, PstType.Integer32), (0x0E17, PstType.Integer32),
            (0x0E1B, PstType.Boolean), (0x0C1A, PstType.String), (0x3007, PstType.Time), (0x3008, PstType.Time),
        };

        private void WriteFolder(PstFolder folder, uint parentNid)
        {
            writer.WriteNode(FolderNode(folder.Nid, parentNid, folder.Name, folder.Rows.Count, folder.Unread, folder.Children.Count > 0));
            WriteFolderTables(folder.Nid, folder.Children.Select(c => (c.Nid, FolderRow(c))).ToList(), folder.Rows);
            foreach (PstFolder child in folder.Children)
            {
                WriteFolder(child, folder.Nid);
            }
        }

        private static Dictionary<ushort, object> FolderRow(PstFolder child) => new()
        {
            [0x3001] = child.Name, [0x3602] = child.Rows.Count, [0x3603] = child.Unread, [0x360A] = child.Children.Count > 0, [0x3613] = "IPF.Note",
        };

        private static PstNode FolderNode(uint nid, uint parent, string name, int count, int unread, bool hasChildren)
        {
            var node = new PstNode(nid, parent);
            PstLtp.BuildPropertyContext(node, new[]
            {
                new PstProperty(0x3001, PstType.String, name), new PstProperty(0x3602, PstType.Integer32, count), new PstProperty(0x3603, PstType.Integer32, unread),
                new PstProperty(0x360A, PstType.Boolean, hasChildren), new PstProperty(0x3613, PstType.String, "IPF.Note"), new PstProperty(0x6643, PstType.Integer32, 0),
            });
            return node;
        }

        private void WriteFolderTables(uint folderNid, List<(uint Nid, Dictionary<ushort, object> Values)> children, List<(uint RowId, Dictionary<ushort, object> Values)> messages)
        {
            int index = (int)(folderNid >> 5);
            var hierarchy = new PstNode(PstCodec.Nid(PstNidType.HierarchyTable, index));
            PstLtp.BuildTableContext(hierarchy, HierarchyColumns, children.Select(c => (c.Nid, c.Values)).ToList());
            writer.WriteNode(hierarchy);
            var contents = new PstNode(PstCodec.Nid(PstNidType.ContentsTable, index));
            PstLtp.BuildTableContext(contents, ContentsColumns, messages.Select(m => (m.RowId, m.Values)).ToList());
            writer.WriteNode(contents);
            var associated = new PstNode(PstCodec.Nid(PstNidType.AssocContentsTable, index));
            PstLtp.BuildTableContext(associated, new (ushort, PstType)[] { (0x0017, PstType.Integer32), (0x001A, PstType.String), (0x0037, PstType.String) }, new List<(uint, Dictionary<ushort, object>)>());
            writer.WriteNode(associated);
        }

        private static byte[] EntryId(byte[] key, uint nid) => new LeWriter().U32(0).Bytes(key).U32(nid).ToArray();

        /// <summary>Writes the folder nodes, the message store and the name map, then the indexes and the header. Closes the file.</summary>
        public void Finish()
        {
            WriteFolder(top, RootFolderNid);

            writer.WriteNode(FolderNode(RootFolderNid, RootFolderNid, string.Empty, 0, 0, true));
            WriteFolderTables(RootFolderNid, new List<(uint, Dictionary<ushort, object>)> { (top.Nid, FolderRow(top)) }, new List<(uint, Dictionary<ushort, object>)>());

            var store = new PstNode(0x21);
            PstLtp.BuildPropertyContext(store, new[]
            {
                new PstProperty(0x0FF9, PstType.Binary, recordKey), new PstProperty(0x3001, PstType.String, storeName),
                new PstProperty(0x35E0, PstType.Binary, EntryId(recordKey, top.Nid)), new PstProperty(0x35E3, PstType.Binary, EntryId(recordKey, deleted.Nid)),
                new PstProperty(0x35DF, PstType.Integer32, 0x9), new PstProperty(0x67FF, PstType.Integer32, 0),
            });
            writer.WriteNode(store);

            var names = new PstNode(0x61);
            PstLtp.BuildPropertyContext(names, new[]
            {
                new PstProperty(0x0001, PstType.Integer32, 251),
                new PstProperty(0x0002, PstType.Binary, new Guid("00062008-0000-0000-C000-000000000046").ToByteArray()),
                new PstProperty(0x0003, PstType.Binary, new LeWriter().U32(0x8514).U16((3 << 1) | 0).U16(0).ToArray()),
                new PstProperty(0x0004, PstType.Binary, new byte[4]),
            });
            writer.WriteNode(names);
            writer.Finish();
        }
    }
}
