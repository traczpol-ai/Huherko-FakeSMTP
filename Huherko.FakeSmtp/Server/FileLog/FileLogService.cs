using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Service;
using Serilog;

namespace Huherko.FakeSmtp.Server.FileLog
{
    /// <summary>ADR-093: takes events for the log files. It never throws and never waits for the disk.</summary>
    public interface IFileLog
    {
        void Write(FileLogRecord record);
    }

    /// <summary>State of the log files for Diagnostics.</summary>
    public sealed class FileLogStatus
    {
        public bool Enabled { get; init; }
        public string Format { get; init; }
        public string Directory { get; init; }
        public int Files { get; init; }
        public long SizeBytes { get; init; }
        public DateTime? LastWriteAt { get; init; }
        public long EventsWritten { get; init; }

        /// <summary>Events that are in no file, because the disk could not be written for too long.</summary>
        public long EventsDropped { get; init; }

        /// <summary>The current problem, or null when writing works.</summary>
        public string Error { get; init; }
    }

    /// <summary>
    /// ADR-093: writes every log also to files, one event per line, for a log collector (Wazuh, Splunk, Elastic...).
    /// <para><c>fakesmtp-&lt;log&gt;.&lt;ext&gt;</c> is the file being written. At the first event of a new UTC day, or when it is full, it moves to
    /// <c>archive/fakesmtp-&lt;log&gt;-&lt;day&gt;.&lt;number&gt;.&lt;ext&gt;</c> and an empty file takes its place. Collectors follow a file that is renamed; the archive
    /// is a folder of its own, so a pattern for the active files never matches the same events again.</para>
    /// <para>Events wait in memory and one background task writes them, so a slow disk does not slow the servers down. Before the start and
    /// after the stop of the application (and in the command line tools) an event is written at once.</para>
    /// </summary>
    public sealed partial class FileLogService : IFileLog, IHostedService, IDisposable
    {
        public const string ArchiveDirectory = "archive";
        public const int QueueCapacity = 20_000;
        private const int BatchSize = 1000;

        /// <summary>How long after switching off the change of the settings is still recorded: the settings file can be reloaded before the audit entry is written.</summary>
        private static readonly TimeSpan SwitchOffGrace = TimeSpan.FromSeconds(30);

        private readonly IOptionsMonitor<ServerOptions> options;
        private readonly ServerLogService serverLog;
        private readonly TimeProvider time;
        private readonly FileLogFormatter formatter;
        private readonly IDisposable optionsSubscription;
        private readonly object switchGate = new();
        private readonly object fileGate = new();
        private readonly Channel<FileLogRecord> queue = Channel.CreateBounded<FileLogRecord>(new BoundedChannelOptions(QueueCapacity) { SingleReader = true });
        private readonly CancellationTokenSource stopping = new();
        private readonly Dictionary<string, DateTime> nextRotationAttempt = new(StringComparer.Ordinal);

        private volatile bool queued;
        private Task writer;
        private bool subscribedToServerLog;
        private long replayedUpTo = -1;
        private bool enabled;
        private DateTime? switchedOffAt;
        private volatile bool maintenanceDue = true;
        private volatile TaskCompletionSource settingsChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile string error;
        private long written;
        private long dropped;
        private long droppedReported;
        private long lastWriteTicks;

        /// <summary>How often old files are looked for and a quiet log moves to the archive.</summary>
        internal TimeSpan MaintenanceInterval { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>Pause between batches, so that a busy server does not open the files for every single event.</summary>
        internal TimeSpan BatchDelay { get; set; } = TimeSpan.FromMilliseconds(200);

        internal TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(5);

        public FileLogService(IOptionsMonitor<ServerOptions> options, ServerLogService serverLog = null, TimeProvider time = null)
        {
            this.options = options;
            this.serverLog = serverLog;
            this.time = time ?? TimeProvider.System;
            formatter = new FileLogFormatter(Environment.MachineName,
                Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0");
            enabled = options.CurrentValue.FileLogEnabled;
            optionsSubscription = options.OnChange((_, _) => OnOptionsChanged());
        }

        private DateTime Now => time.GetUtcNow().UtcDateTime;

        public void Write(FileLogRecord record)
        {
            if (record == null || (!options.CurrentValue.FileLogEnabled && !IsSwitchOffItself(record)))
            {
                return;
            }

            Enqueue(record);
        }

        private bool IsSwitchOffItself(FileLogRecord record)
        {
            if (record.Action != AuditActions.SettingsUpdated)
            {
                return false;
            }

            lock (switchGate)
            {
                return switchedOffAt is DateTime at && Now - at < SwitchOffGrace;
            }
        }

        private void Enqueue(FileLogRecord record)
        {
            if (queued && queue.Writer.TryWrite(record))
            {
                return;
            }

            if (queued)
            {
                Interlocked.Increment(ref dropped); // the queue is full
                return;
            }

            try
            {
                WriteToFile(record.Log, [record]);
            }
            catch (Exception e) when (IsDiskProblem(e))
            {
                Interlocked.Increment(ref dropped);
                error = e.Message;
            }
        }

        private void OnOptionsChanged()
        {
            maintenanceDue = true;
            settingsChanged.TrySetResult(); // the files of a new format are created now, also when nothing is logged
            lock (switchGate)
            {
                bool now = options.CurrentValue.FileLogEnabled;
                if (now == enabled)
                {
                    return;
                }

                enabled = now;
                switchedOffAt = now ? null : Now;
                // Also when switching off: a collector must be able to tell "switched off" from "nothing happens".
                Enqueue(FileLogRecord.Marker(now ? "file_log.enabled" : "file_log.disabled",
                    now ? "Logging to files was switched on" : "Logging to files was switched off",
                    now ? FileLogSeverity.Information : FileLogSeverity.Warning, Now));
            }
        }

        // ---- background task ------------------------------------------------------------------------------------------

        public Task StartAsync(CancellationToken cancellationToken)
        {
            queued = true;
            writer = Task.Run(RunAsync, CancellationToken.None);
            if (serverLog != null)
            {
                lock (serverLog.EmitGate)
                {
                    // The lines from before this point (version, data directory, settings) are only in the memory buffer.
                    foreach (LogEntry entry in serverLog.GetAllLogEntries())
                    {
                        replayedUpTo = Math.Max(replayedUpTo, entry.Sequence);
                        Write(FileLogRecord.FromServerLog(entry));
                    }

                    serverLog.LogReceived += OnServerLog;
                    subscribedToServerLog = true;
                }
            }

            return Task.CompletedTask;
        }

        private void OnServerLog(object sender, LogEntry entry)
        {
            if (entry.Sequence > replayedUpTo)
            {
                Write(FileLogRecord.FromServerLog(entry));
            }
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            if (writer == null)
            {
                return;
            }

            queued = false; // from now on events are written at once
            queue.Writer.TryComplete();
            await stopping.CancelAsync();
            await writer.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        public void Dispose()
        {
            optionsSubscription?.Dispose();
            if (subscribedToServerLog)
            {
                serverLog.LogReceived -= OnServerLog;
                subscribedToServerLog = false;
            }

            queued = false;
            queue.Writer.TryComplete();
            stopping.Cancel();
        }

        private async Task RunAsync()
        {
            Task<bool> next = null;
            var batch = new List<FileLogRecord>(BatchSize);
            while (true)
            {
                if (settingsChanged.Task.IsCompleted)
                {
                    settingsChanged = new(TaskCreationOptions.RunContinuationsAsynchronously); // before the check below: a change is never missed
                }

                if (maintenanceDue)
                {
                    maintenanceDue = false;
                    Maintain();
                }

                next ??= queue.Reader.WaitToReadAsync().AsTask();
                if (await Task.WhenAny(next, settingsChanged.Task, Task.Delay(MaintenanceInterval)) != next)
                {
                    maintenanceDue = true;
                    continue;
                }

                if (!await next)
                {
                    return;
                }

                next = null;
                batch.Clear();
                while (batch.Count < BatchSize && queue.Reader.TryRead(out FileLogRecord record))
                {
                    batch.Add(record);
                }

                foreach (var group in batch.GroupBy(r => r.Log, StringComparer.Ordinal))
                {
                    await WriteWithRetryAsync(group.Key, group.ToList());
                }

                ReportDropped();
                await Pause(batch.Count == BatchSize ? TimeSpan.Zero : BatchDelay);
            }
        }

        /// <summary>A full or missing disk: the events stay in memory and wait, up to <see cref="QueueCapacity"/> of them.</summary>
        private async Task WriteWithRetryAsync(string log, List<FileLogRecord> records)
        {
            while (true)
            {
                try
                {
                    WriteToFile(log, records);
                    return;
                }
                catch (Exception e) when (IsDiskProblem(e))
                {
                    bool first = error == null;
                    error = e.Message;
                    if (first)
                    {
                        Log.ForContext<FileLogService>().Error("Log files cannot be written ({reason}). Events wait in memory and writing is tried again", e.Message);
                    }

                    if (stopping.IsCancellationRequested || !options.CurrentValue.FileLogEnabled)
                    {
                        Interlocked.Add(ref dropped, records.Count);
                        return;
                    }

                    await Pause(RetryDelay);
                }
            }
        }

        private async Task Pause(TimeSpan delay) =>
            await Task.Delay(delay, stopping.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        private void ReportDropped()
        {
            long total = Interlocked.Read(ref dropped);
            if (error != null || total == droppedReported)
            {
                return;
            }

            long count = total - droppedReported;
            // While the queue is still full there is no room for this note either; the next batch tries again.
            if (queue.Writer.TryWrite(FileLogRecord.Marker("file_log.events_dropped", $"{count} event(s) could not be written to the log files", FileLogSeverity.Error, Now,
                    new KeyValuePair<string, object>("count", count))))
            {
                droppedReported = total;
            }
        }

        private static bool IsDiskProblem(Exception e) => e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException;

        // ---- files ----------------------------------------------------------------------------------------------------

        private void WriteToFile(string log, IReadOnlyList<FileLogRecord> records)
        {
            ServerOptions current = options.CurrentValue;
            string directory = FileLogSettings.Directory(current);
            string path = Path.Combine(directory, ActiveName(log, current.FileLogFormat));
            long limit = FileLogSettings.FileBytes(current);

            lock (fileGate)
            {
                CreateDirectory(directory);
                int done = 0;
                while (done < records.Count)
                {
                    RotateIfOld(path);
                    bool full = false;
                    using (FileStream stream = OpenForAppend(path))
                    {
                        long start = stream.Length;
                        try
                        {
                            EndUnfinishedLine(stream);
                            long length = stream.Length;
                            int count = 0;
                            bool rotationAllowed = RotationAllowed(path);
                            for (; done + count < records.Count; count++)
                            {
                                byte[] line = formatter.Format(records[done + count], current.FileLogFormat);
                                if (length > 0 && length + line.Length > limit && rotationAllowed)
                                {
                                    full = true;
                                    break;
                                }

                                stream.Write(line);
                                length += line.Length;
                            }

                            stream.Flush();
                            done += count;
                            Interlocked.Add(ref written, count);
                        }
                        catch (IOException)
                        {
                            TryTruncate(stream, start); // half a line would join the next event; the whole part is written again
                            throw;
                        }
                    }

                    if (full)
                    {
                        Rotate(path);
                    }
                }

                Interlocked.Exchange(ref lastWriteTicks, Now.Ticks);
                if (error != null)
                {
                    error = null;
                    Log.ForContext<FileLogService>().Information("Log files are written again");
                }
            }
        }

        /// <summary>
        /// Goes to the end of the file. After a power failure or a killed process the last line can be cut; without a line break the next event
        /// would join it and a collector would drop both.
        /// </summary>
        private static void EndUnfinishedLine(FileStream stream)
        {
            if (stream.Length == 0)
            {
                return;
            }

            stream.Seek(-1, SeekOrigin.End);
            if (stream.ReadByte() != '\n')
            {
                stream.WriteByte((byte)'\n');
                stream.Flush();
            }
        }

        private static void TryTruncate(FileStream stream, long length)
        {
            try
            {
                stream.SetLength(length);
            }
            catch (IOException)
            {
                // nothing more can be done on this disk
            }
        }

        private static FileStream OpenForAppend(string path)
        {
            // One writer at a time (the service and, for example, --reset-admin-password); readers are welcome.
            var settings = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.Read, BufferSize = 64 * 1024 };
            if (!OperatingSystem.IsWindows())
            {
                settings.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
            }

            return new FileStream(path, settings);
        }

        private static void CreateDirectory(string path)
        {
            if (Directory.Exists(path))
            {
                return;
            }

            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(path);
            }
            else
            {
                Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
            }
        }

        private static string ActiveName(string log, FileLogFormat format) => $"fakesmtp-{log}.{FileLogFormatter.Extension(format)}";

        private void RotateIfOld(string path)
        {
            var file = new FileInfo(path);
            if (file.Exists && file.Length > 0 && file.LastWriteTimeUtc.Date < Now.Date && RotationAllowed(path))
            {
                Rotate(path);
            }
        }

        private bool RotationAllowed(string path) => !nextRotationAttempt.TryGetValue(path, out DateTime next) || Now >= next;

        /// <summary>Moves a file to the archive. When another program holds it, writing goes on in the same file and the move is tried again in a minute.</summary>
        private void Rotate(string path)
        {
            try
            {
                Match name = ActiveFile().Match(Path.GetFileName(path));
                string archive = Path.Combine(Path.GetDirectoryName(path), ArchiveDirectory);
                CreateDirectory(archive);
                string prefix = $"fakesmtp-{name.Groups["log"].Value}-{File.GetLastWriteTimeUtc(path).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.";
                int number = Directory.EnumerateFiles(archive, prefix + "*")
                    .Select(f => ArchivedFile().Match(Path.GetFileName(f)))
                    .Where(m => m.Success).Select(m => int.Parse(m.Groups["number"].Value, CultureInfo.InvariantCulture))
                    .DefaultIfEmpty(0).Max() + 1;
                File.Move(path, Path.Combine(archive, $"{prefix}{number:000}.{name.Groups["ext"].Value}"));
                nextRotationAttempt.Remove(path);
                maintenanceDue = true;
            }
            catch (Exception e) when (IsDiskProblem(e))
            {
                nextRotationAttempt[path] = Now.AddMinutes(1);
            }
        }

        /// <summary>
        /// Creates the active files (a collector on Linux starts reading a new file at its end, so the file has to be there before the first
        /// event), archives files of an earlier day and deletes the archive over the limits. The limits also apply while the option is off.
        /// </summary>
        internal void Maintain()
        {
            ServerOptions current = options.CurrentValue;
            try
            {
                string directory = FileLogSettings.Directory(current);
                lock (fileGate)
                {
                    if (current.FileLogEnabled)
                    {
                        CreateDirectory(directory);
                    }
                    else if (!Directory.Exists(directory))
                    {
                        return;
                    }

                    foreach (string path in Directory.EnumerateFiles(directory, "fakesmtp-*").Where(f => ActiveFile().IsMatch(Path.GetFileName(f))).ToList())
                    {
                        RotateIfOld(path);
                        if (File.Exists(path) && new FileInfo(path).Length == 0
                            && !(current.FileLogEnabled && path.EndsWith("." + FileLogFormatter.Extension(current.FileLogFormat), StringComparison.Ordinal)))
                        {
                            File.Delete(path); // empty file of another format
                        }
                    }

                    if (current.FileLogEnabled)
                    {
                        foreach (string log in FileLogNames.All)
                        {
                            OpenForAppend(Path.Combine(directory, ActiveName(log, current.FileLogFormat))).Dispose();
                        }
                    }

                    DeleteOldFiles(directory, current);
                }
            }
            catch (Exception e) when (IsDiskProblem(e))
            {
                Log.ForContext<FileLogService>().Debug(e, "Maintenance of the log files failed; it is tried again");
            }
        }

        private void DeleteOldFiles(string directory, ServerOptions current)
        {
            string archive = Path.Combine(directory, ArchiveDirectory);
            if (!Directory.Exists(archive))
            {
                return;
            }

            var files = new List<(FileInfo File, DateTime Day, int Number)>();
            foreach (FileInfo file in new DirectoryInfo(archive).EnumerateFiles("fakesmtp-*"))
            {
                Match name = ArchivedFile().Match(file.Name); // only names of this program: a file of somebody else is never deleted
                if (name.Success && DateTime.TryParseExact(name.Groups["day"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day))
                {
                    files.Add((file, day, int.Parse(name.Groups["number"].Value, CultureInfo.InvariantCulture)));
                }
            }

            DateTime oldest = Now.Date.AddDays(-FileLogSettings.Days(current));
            long size = files.Sum(f => f.File.Length) + ActiveFiles(directory).Sum(f => f.Length);
            long limit = FileLogSettings.TotalBytes(current);
            foreach (var (file, day, _) in files.OrderBy(f => f.Day).ThenBy(f => f.File.LastWriteTimeUtc).ThenBy(f => f.Number))
            {
                if (day >= oldest && size <= limit)
                {
                    break;
                }

                long length = file.Length;
                try
                {
                    file.Delete();
                    size -= length;
                }
                catch (Exception e) when (IsDiskProblem(e))
                {
                    // held by another program; the next pass tries again
                }
            }
        }

        private static IEnumerable<FileInfo> ActiveFiles(string directory) =>
            new DirectoryInfo(directory).EnumerateFiles("fakesmtp-*").Where(f => ActiveFile().IsMatch(f.Name));

        public FileLogStatus GetStatus()
        {
            ServerOptions current = options.CurrentValue;
            string directory = null;
            int files = 0;
            long size = 0;
            string problem = error;
            try
            {
                directory = FileLogSettings.Directory(current);
                if (Directory.Exists(directory))
                {
                    string archive = Path.Combine(directory, ArchiveDirectory);
                    foreach (FileInfo file in ActiveFiles(directory).Concat(Directory.Exists(archive)
                                 ? new DirectoryInfo(archive).EnumerateFiles("fakesmtp-*").Where(f => ArchivedFile().IsMatch(f.Name)) : []))
                    {
                        files++;
                        size += file.Length;
                    }
                }
            }
            catch (Exception e) when (IsDiskProblem(e))
            {
                problem ??= e.Message;
            }

            long last = Interlocked.Read(ref lastWriteTicks);
            return new FileLogStatus
            {
                Enabled = current.FileLogEnabled,
                Format = current.FileLogFormat.ToString(),
                Directory = directory,
                Files = files,
                SizeBytes = size,
                LastWriteAt = last == 0 ? null : new DateTime(last, DateTimeKind.Utc),
                EventsWritten = Interlocked.Read(ref written),
                EventsDropped = Interlocked.Read(ref dropped),
                Error = current.FileLogEnabled ? problem : null,
            };
        }

        [GeneratedRegex(@"^fakesmtp-(?<log>server|audit|read|smtp-session|csp)\.(?<ext>json|ecs\.ndjson|gelf\.ndjson|cef\.log|leef\.log)$", RegexOptions.CultureInvariant)]
        private static partial Regex ActiveFile();

        [GeneratedRegex(@"^fakesmtp-(?<log>server|audit|read|smtp-session|csp)-(?<day>\d{4}-\d{2}-\d{2})\.(?<number>\d{3,8})\.(?<ext>json|ecs\.ndjson|gelf\.ndjson|cef\.log|leef\.log)$", RegexOptions.CultureInvariant)]
        private static partial Regex ArchivedFile();
    }
}
