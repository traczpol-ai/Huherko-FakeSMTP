using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Serilog;

namespace Huherko.FakeSmtp.Server.Acl
{
    /// <summary>
    /// ADR-091: the <c>Bcc</c> and <c>Resent-Bcc</c> headers that a sender left in the message. They name hidden recipients, so they
    /// follow the same permission as the envelope (<see cref="AccessPrincipal.CanViewAllRecipients"/>, ADR-037): administrators see
    /// them, a User only when an administrator gave the permission. The stored message never changes; the headers are left out of
    /// the bytes given to the reader. Every channel that returns message content uses <see cref="ForPrincipal"/>.
    /// Headers inside an attached message belong to the attachment and stay.
    /// </summary>
    public static class HiddenRecipientHeaders
    {
        public const int BackfillBatchSize = 50;

        private static readonly string[] Names = { "Bcc", "Resent-Bcc" };

        /// <summary>The message content that the principal may read. Returns the same array when nothing has to be hidden.</summary>
        public static byte[] ForPrincipal(byte[] data, AccessPrincipal principal) =>
            principal != null && principal.CanViewAllRecipients ? data : Remove(data);

        /// <summary>Number of bytes that <see cref="Remove"/> leaves out; stored in <see cref="Message.HiddenHeaderLength"/>.</summary>
        public static int Length(byte[] data) => data == null ? 0 : data.Length - Remove(data).Length;

        /// <summary>
        /// The content without the hidden headers and their continuation lines; every other byte is unchanged. The header block ends at
        /// the first empty line. The work is done on bytes, so it also covers messages that cannot be parsed as MIME.
        /// </summary>
        public static byte[] Remove(byte[] data)
        {
            if (data == null || data.Length == 0)
            {
                return data;
            }

            List<(int Start, int End)> hidden = null;
            bool hiding = false;
            int start = 0;
            while (start < data.Length)
            {
                int lineFeed = Array.IndexOf(data, (byte)'\n', start);
                int end = lineFeed < 0 ? data.Length : lineFeed + 1;
                int contentEnd = lineFeed < 0 ? end : lineFeed;
                if (contentEnd > start && data[contentEnd - 1] == '\r')
                {
                    contentEnd--;
                }

                if (contentEnd == start)
                {
                    break;
                }

                bool continuation = data[start] is (byte)' ' or (byte)'\t';
                hiding = continuation ? hiding : IsHiddenHeader(data, start, contentEnd);
                if (hiding)
                {
                    (hidden ??= new List<(int, int)>()).Add((start, end));
                }

                start = end;
            }

            if (hidden == null)
            {
                return data;
            }

            var result = new byte[data.Length - hidden.Sum(h => h.End - h.Start)];
            int source = 0;
            int target = 0;
            foreach ((int hiddenStart, int hiddenEnd) in hidden)
            {
                Array.Copy(data, source, result, target, hiddenStart - source);
                target += hiddenStart - source;
                source = hiddenEnd;
            }

            Array.Copy(data, source, result, target, data.Length - source);
            return result;
        }

        private static bool IsHiddenHeader(byte[] data, int start, int end)
        {
            if (start == 0 && end >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            {
                start = 3; // byte order mark
            }

            int colon = Array.IndexOf(data, (byte)':', start, end - start);
            if (colon < 0 || colon - start > 64)
            {
                return false;
            }

            string name = Encoding.ASCII.GetString(data, start, colon - start).TrimEnd(' ', '\t');
            return Names.Contains(name, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Fills <see cref="Message.HiddenHeaderLength"/> of messages stored by an older version. The search text of a message that is
        /// not valid MIME is its whole source, so the headers are removed from it too. Runs at startup; does nothing the next time.
        /// </summary>
        public static int Backfill(FakeSmtpDbContext context, int batchSize = BackfillBatchSize)
        {
            ArgumentNullException.ThrowIfNull(context);
            int processed = 0;
            while (true)
            {
                List<Message> batch = context.Messages.Where(m => m.HiddenHeaderLength == null).OrderBy(m => m.Id).Take(batchSize).ToList();
                if (batch.Count == 0)
                {
                    break;
                }

                foreach (Message message in batch)
                {
                    message.HiddenHeaderLength = Length(message.Data);
                    if (message.HiddenHeaderLength > 0 && !string.IsNullOrEmpty(message.MimeParseError))
                    {
                        message.BodyText = Encoding.UTF8.GetString(Remove(message.Data));
                    }
                }

                context.SaveChanges();
                context.ChangeTracker.Clear();
                processed += batch.Count;
            }

            if (processed > 0)
            {
                Log.Information("Checked {count} stored messages for Bcc headers", processed);
            }

            return processed;
        }
    }
}
