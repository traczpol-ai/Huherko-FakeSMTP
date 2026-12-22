using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Huherko.FakeSmtp.Server
{
    internal static class Pop3ProtocolHelper
    {
        internal const int ChunkSize = 32 * 1024;

        /// <summary>Longest time one chunk may wait for the client; afterwards the session ends.</summary>
        internal static readonly TimeSpan ChunkWriteTimeout = TimeSpan.FromMinutes(2);

        // Writes the raw message bytes to the output stream performing POP3 dot-stuffing in a binary safe manner.
        public static async Task WriteDotStuffedMessageAsync(Stream outputStream, byte[] data, CancellationToken cancellationToken = default)
        {
            if (outputStream == null) throw new ArgumentNullException(nameof(outputStream));
            if (data == null) data = Array.Empty<byte>();

            // S11-008: the bytes are collected in a buffer. Writing them one by one to a socket or TLS stream costs a system call (and a
            // TLS record) per byte. The five spare bytes hold a stuffed dot or the final CRLF and the end marker.
            byte[] buffer = new byte[ChunkSize + 5];
            int used = 0;

            bool atLineStart = true;
            for (int i = 0; i < data.Length; i++)
            {
                byte b = data[i];

                if (atLineStart && b == (byte)'.')
                {
                    // Write an extra dot for dot-stuffing
                    buffer[used++] = (byte)'.';
                }

                buffer[used++] = b;

                // Track line starts. Consider '\n' as line terminator (handles both LF and CRLF)
                atLineStart = (b == (byte)'\n');

                if (used >= ChunkSize)
                {
                    await WriteChunkAsync(outputStream, buffer, used, cancellationToken).ConfigureAwait(false);
                    used = 0;
                }
            }

            // Ensure final CRLF before end marker
            bool endsWithCRLF = data.Length >= 2 && data[data.Length - 2] == (byte)'\r' && data[data.Length - 1] == (byte)'\n';
            if (!endsWithCRLF)
            {
                buffer[used++] = (byte)'\r';
                buffer[used++] = (byte)'\n';
            }

            // Write terminating dot on its own line
            buffer[used++] = (byte)'.';
            buffer[used++] = (byte)'\r';
            buffer[used++] = (byte)'\n';
            await WriteChunkAsync(outputStream, buffer, used, cancellationToken).ConfigureAwait(false);

            await outputStream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>A client that stops reading must not hold its connection slot without limit.</summary>
        private static async Task WriteChunkAsync(Stream outputStream, byte[] buffer, int count, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ChunkWriteTimeout);
            await outputStream.WriteAsync(buffer.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
        }
    }
}
