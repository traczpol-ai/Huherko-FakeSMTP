// <copyright file="DataVerb.cs" company="Rnwood.SmtpServer project contributors">
// Copyright (c) Rnwood.SmtpServer project contributors. All rights reserved.
// Licensed under the BSD license. See LICENSE.md file in the project root for full license information.
// </copyright>

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Rnwood.SmtpServer.Verbs;

/// <summary>
///     Defines the <see cref="DataVerb" />.
/// </summary>
public class DataVerb : IVerb
{
    /// <summary>
    ///     RA-005 / R5-007: upper bound of bytes buffered by all DATA transactions together; beyond it the sender gets 452.
    ///     The default is one eighth of the memory the process may use (the container or cgroup limit when there is one), between 64 MB
    ///     and 512 MB. A buffered message really occupies about three times its size (stream growth, the copy made when the stream is
    ///     closed, parsing), so the budget keeps the SMTP buffers below roughly 40% of the memory limit.
    /// </summary>
    public static long MaxInFlightBytes { get; set; } = DefaultInFlightBytes();

    private static long DefaultInFlightBytes()
    {
        const long min = 64L * 1024 * 1024;
        const long max = 512L * 1024 * 1024;
        long available = System.GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return available <= 0 ? max : System.Math.Min(max, System.Math.Max(min, available / 8));
    }

    private static long inFlightBytes;

    private readonly byte[] CRLF_BYTES = "\r\n"u8.ToArray();

    /// <inheritdoc />
    public virtual async Task Process(IConnection connection, SmtpCommand command)
    {
        // R5-007: the reservation lives until the whole transaction is over (including OnMessageCompleted and the commit that parses and stores
        // the message), not only while the data is read; otherwise finished messages that are still being processed no longer count.
        long[] reserved = new long[1];
        try
        {
            await ProcessData(connection, command, reserved).ConfigureAwait(false);
        }
        finally
        {
            System.Threading.Interlocked.Add(ref inFlightBytes, -reserved[0]);
        }
    }

    private async Task ProcessData(IConnection connection, SmtpCommand command, long[] reservedBytes)
    {
        if (connection.CurrentMessage == null)
        {
            await connection.WriteResponse(new SmtpResponse(
                StandardSmtpResponseCode.BadSequenceOfCommands,
                "Bad sequence of commands")).ConfigureAwait(false);
            return;
        }

        // RFC 5321 4.1.1.4 / 4.1.4: DATA without a valid recipient is a bad sequence (stage 10 conformance test).
        if (connection.CurrentMessage.Recipients.Count == 0)
        {
            await connection.WriteResponse(new SmtpResponse(
                StandardSmtpResponseCode.BadSequenceOfCommands,
                "Bad sequence of commands (no valid recipients)")).ConfigureAwait(false);
            return;
        }

        // S11-018: line ending of the DATA command itself, read before the message data overwrites it.
        bool clientUsesBareLineFeeds = connection.LastLineHadBareLineFeed;

        // Reset bare line feed tracking for this message
        connection.CurrentMessage.HasBareLineFeed = false;

        connection.CurrentMessage.SecureConnection = connection.Session.SecureConnection;

        long? maxMessageSize =
            await connection.Server.Options.GetMaximumMessageSize(connection).ConfigureAwait(false);
        bool shouldValidateMessageSize = maxMessageSize.HasValue && maxMessageSize > 0;

        await connection.WriteResponse(new SmtpResponse(
            StandardSmtpResponseCode.StartMailInputEndWithDot,
            "End message with period")).ConfigureAwait(false);
        await connection.Session.AppendLineToSessionLog("[message data omitted]").ConfigureAwait(false);

        long messageSize = 0;
        bool messageSizeExceeded = false;
        bool memoryBudgetExceeded = false;

        try
        {
            using (Stream messageStream = await connection.CurrentMessage.WriteData().ConfigureAwait(false))
            {
                bool firstLine = true;
                bool? previousLineBare = null;

                do
                {
                    byte[] data = await connection.ReadLineBytes().ConfigureAwait(false);

                    // RA-004, S11-018 (SMTP smuggling): a lone "." ends DATA only as <CRLF>.<CRLF>. <LF>.<LF> counts only for a client
                    // that ended the DATA command itself with a bare LF (a script or telnet); a relay that passes a message on uses CRLF
                    // for its commands, so an <LF>.<LF> inside the message it carries is data. Mixed endings are always data.
                    bool thisLineBare = connection.LastLineHadBareLineFeed;
                    bool isTerminator = "."u8.SequenceEqual(data)
                                        && (previousLineBare ?? thisLineBare) == thisLineBare
                                        && (!thisLineBare || clientUsesBareLineFeeds);
                    previousLineBare = thisLineBare;

                    if (!isTerminator)
                    {
                        data = ProcessLine(data);

                        // Check for bare line feed
                        if (connection.LastLineHadBareLineFeed)
                        {
                            connection.CurrentMessage.HasBareLineFeed = true;
                        }

                        long additionalSize = data.LongLength + (firstLine ? 0 : CRLF_BYTES.Length);
                        if (shouldValidateMessageSize && additionalSize > maxMessageSize.Value - messageSize)
                        {
                            messageSizeExceeded = true;
                            break;
                        }

                        long chunk = additionalSize;
                        if (System.Threading.Interlocked.Add(ref inFlightBytes, chunk) > MaxInFlightBytes)
                        {
                            System.Threading.Interlocked.Add(ref inFlightBytes, -chunk);
                            memoryBudgetExceeded = true;
                            break;
                        }

                        reservedBytes[0] += chunk;

                        if (!firstLine)
                        {
                            messageSize += CRLF_BYTES.Length;
                            messageStream.Write(CRLF_BYTES, 0, CRLF_BYTES.Length);
                        }

                        messageSize += data.Length;
                        messageStream.Write(data, 0, data.Length);
                    }
                    else
                    {
                        break;
                    }

                    firstLine = false;
                } while (true);

                if (!messageSizeExceeded && !memoryBudgetExceeded)
                {
                    await messageStream.FlushAsync().ConfigureAwait(false);
                }
            }
        }
        catch (ConnectionUnexpectedlyClosedException)
        {
            await connection.AbortMessage().ConfigureAwait(false);
            throw;
        }

        if (memoryBudgetExceeded)
        {
            await connection.AbortMessage().ConfigureAwait(false);
            try
            {
                await connection.WriteResponse(new SmtpResponse(452, "Insufficient system storage, try again later")).ConfigureAwait(false);
            }
            finally
            {
                await connection.CloseConnection().ConfigureAwait(false);
            }

            return;
        }

        if (messageSizeExceeded)
        {
            await connection.AbortMessage().ConfigureAwait(false);
            try
            {
                await connection.WriteResponse(
                    new SmtpResponse(
                        StandardSmtpResponseCode.ExceededStorageAllocation,
                        "Message exceeds fixed size limit")).ConfigureAwait(false);
            }
            finally
            {
                await connection.CloseConnection().ConfigureAwait(false);
            }

            return;
        }

        bool committed = false;
        try
        {
            await connection.Server.Options.OnMessageCompleted(connection).ConfigureAwait(false);

            // QA-002: the message is committed (stored by the application) BEFORE the 250 reply. Acknowledging first
            // let a crash or a storage failure lose mail the client already considered delivered (RFC 5321 4.1.1.4:
            // 250 means the receiver took responsibility for the message). A failure while committing now reaches
            // the client as an error so it retries instead of assuming success.
            await connection.CommitMessage().ConfigureAwait(false);
            committed = true;
            await connection.WriteResponse(new SmtpResponse(StandardSmtpResponseCode.OK, "Mail accepted"))
                .ConfigureAwait(false);
        }
        catch (SmtpServerException ex)
        {
            await connection.AbortMessage().ConfigureAwait(false);
            await connection.WriteResponse(ex.SmtpResponse);
        }
        catch
        {
            await connection.AbortMessage().ConfigureAwait(false);

            // S11-034: the client used to see only a closed connection when the message could not be stored. RFC 5321 4.2.5 and 4.5.3.2.6 expect
            // a reply after the data; 451 tells the sender to keep the mail and to try again. The exception itself goes to the session.
            if (!committed)
            {
                try
                {
                    await connection.WriteResponse(new SmtpResponse(451, "The message could not be stored, try again later")).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    // The client is gone; the first exception is the one to report.
                }
            }

            throw;
        }

    }

    /// <summary>
    ///     Processes a line of data from the client removing the escaping of the special end of message character.
    /// </summary>
    /// <param name="data">The line.</param>
    /// <returns>The line of data without escaping of the . character.</returns>
    protected virtual byte[] ProcessLine(byte[] data)
    {
        // Remove escaping of end of message character
        if (data.Length > 0 && data[0] == '.')
        {
            return data.Skip(1).ToArray();
        }

        return data;
    }
}
