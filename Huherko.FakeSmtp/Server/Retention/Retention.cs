using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Settings;
using Serilog;

namespace Huherko.FakeSmtp.Server.Retention
{
    /// <summary>Walidacja ustawień retencji z panelu (etap 14, ADR-034).</summary>
    public static class RetentionSettings
    {
        public const int MaxDays = 3650;
        public const int MinAuditDays = 30;
        public const int MaxStorageMb = 1_000_000;

        public static string Validate(ApiModel.Server server)
        {
            if (server.MessageRetentionDays is < 0 or > MaxDays)
            {
                return $"Message retention days must be between 0 (keep forever) and {MaxDays}.";
            }

            if (server.MessageRetentionMaxStorageMb is < 0 or > MaxStorageMb)
            {
                return $"Message storage limit must be between 0 (no limit) and {MaxStorageMb} MB.";
            }

            if (server.MessageRetentionOverflowAction != null
                && !Enum.TryParse<RetentionOverflowAction>(server.MessageRetentionOverflowAction, true, out _))
            {
                return "Storage overflow action must be WarnOnly or DeleteOldest.";
            }

            if (server.AuditRetentionDays is int audit && audit != 0 && (audit < MinAuditDays || audit > MaxDays))
            {
                return $"Audit log retention must be 0 (keep forever) or between {MinAuditDays} and {MaxDays} days.";
            }

            if (server.NumberOfMessagesToKeep < 0)
            {
                return "Number of messages to keep cannot be negative. Use 0 for no limit.";
            }

            return null;
        }

        /// <summary>Wartości z pliku/CLI poza zakresem są przycinane przy użyciu (zła konfiguracja nie kasuje danych szybciej, niż dopuszcza panel).</summary>
        public static int EffectiveAuditDays(ServerOptions options) =>
            options.AuditRetentionDays <= 0 ? 0 : Math.Clamp(options.AuditRetentionDays, MinAuditDays, MaxDays);

        public static int EffectiveMessageDays(ServerOptions options) =>
            options.MessageRetentionDays <= 0 ? 0 : Math.Min(options.MessageRetentionDays, MaxDays);

        public static TimeSpan EffectiveInterval(ServerOptions options) =>
            TimeSpan.FromMinutes(Math.Clamp(options.RetentionCheckIntervalMinutes, 1, 1440));
    }

    /// <summary>Wynik jednego przebiegu retencji.</summary>
    public sealed class RetentionRunResult
    {
        public DateTime StartedAt { get; init; }
        public DateTime FinishedAt { get; set; }
        public string Trigger { get; init; }
        public int MessagesDeletedByAge { get; set; }
        public int MessagesDeletedByStorage { get; set; }
        public int MessagesDeletedByCountLimit { get; set; }
        public int AuditEventsDeleted { get; set; }

        /// <summary>ADR-088: wpisy logu odczytów usunięte według <c>AuditRetentionDays</c>.</summary>
        public int MessageReadEventsDeleted { get; set; }
        public long StorageBytes { get; set; }
        public long? StorageLimitBytes { get; set; }
        public bool StorageOverLimit { get; set; }
        public string Error { get; set; }
        public bool Succeeded => Error == null;
    }

    /// <summary>
    /// Stan retencji w procesie (diagnostyka): ostatni przebieg, następny termin i licznik wiadomości usuniętych przez
    /// limit liczby na mailbox (<c>NumberOfMessagesToKeep</c>) od ostatniego przebiegu. Te usunięcia dzieją się przy
    /// odbiorze każdej wiadomości, więc audyt dostaje je zbiorczo w przebiegu retencji, a nie po jednym wpisie.
    /// </summary>
    public sealed class RetentionStatus
    {
        private int countTrimmedSinceLastRun;
        private readonly object sync = new();
        private RetentionRunResult lastRun;
        private DateTime? nextRunAt;

        public void AddCountTrimmed(int count)
        {
            if (count > 0)
            {
                Interlocked.Add(ref countTrimmedSinceLastRun, count);
            }
        }

        public int TakeCountTrimmed() => Interlocked.Exchange(ref countTrimmedSinceLastRun, 0);

        public int PendingCountTrimmed => Volatile.Read(ref countTrimmedSinceLastRun);

        public RetentionRunResult LastRun
        {
            get { lock (sync) return lastRun; }
            set { lock (sync) lastRun = value; }
        }

        public DateTime? NextRunAt
        {
            get { lock (sync) return nextRunAt; }
            set { lock (sync) nextRunAt = value; }
        }
    }

    /// <summary>
    /// Jeden przebieg retencji (etap 14, ADR-034): wiek wiadomości → limit miejsca → wiek wpisów audytu. Przebiegi są
    /// serializowane. Każde usunięcie trafia do audit logu jednym zbiorczym wpisem; usunięcie wpisów audytu i wpis
    /// o nim są w jednej transakcji z otwarciem bramki triggera append-only.
    /// </summary>
    public sealed class RetentionRunner
    {
        public const int DeleteBatchSize = 500;

        private static readonly ILogger log = Log.ForContext<RetentionRunner>();
        private readonly SemaphoreSlim runLock = new(1, 1);
        private readonly IServiceScopeFactory scopes;
        private readonly IOptionsMonitor<ServerOptions> options;
        private readonly IAuditLog audit;
        private readonly RetentionStatus status;
        private readonly TimeProvider time;
        private readonly FileLog.IFileLog fileLog;

        public RetentionRunner(IServiceScopeFactory scopes, IOptionsMonitor<ServerOptions> options, IAuditLog audit,
            RetentionStatus status, TimeProvider time = null, FileLog.IFileLog fileLog = null)
        {
            this.scopes = scopes;
            this.options = options;
            this.audit = audit;
            this.status = status;
            this.time = time ?? TimeProvider.System;
            this.fileLog = fileLog;
        }

        public async Task<RetentionRunResult> RunAsync(string trigger, CancellationToken cancellationToken = default) =>
            await RunAsync(trigger, null, cancellationToken);

        /// <summary>Przebieg; <paramref name="requestedBy"/> = login administratora przy uruchomieniu ręcznym.</summary>
        public async Task<RetentionRunResult> RunAsync(string trigger, string requestedBy, CancellationToken cancellationToken = default)
        {
            await runLock.WaitAsync(cancellationToken);
            var result = new RetentionRunResult { StartedAt = Now, Trigger = trigger };
            try
            {
                ServerOptions current = options.CurrentValue;
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<FakeSmtpDbContext>();

                int messageDays = RetentionSettings.EffectiveMessageDays(current);
                if (messageDays > 0)
                {
                    DateTime cutoff = result.StartedAt.AddDays(-messageDays);
                    result.MessagesDeletedByAge = await DeleteMessagesAsync(db,
                        db.Messages.Where(m => m.ReceivedDate < cutoff).OrderBy(m => m.ReceivedDate).Select(m => m.Id), cancellationToken);
                }

                await ApplyStorageLimitAsync(db, current, result, cancellationToken);
                result.MessagesDeletedByCountLimit = status.TakeCountTrimmed();

                if (result.MessagesDeletedByAge + result.MessagesDeletedByStorage > 0)
                {
                    var notifications = scope.ServiceProvider.GetService<INotificationsSender>();
                    if (notifications != null)
                    {
                        await notifications.OnAllMessagesChanged();
                    }
                }

                if (result.MessagesDeletedByAge + result.MessagesDeletedByStorage + result.MessagesDeletedByCountLimit > 0)
                {
                    await audit.RecordAsync(AuditEntry.System(AuditActions.MessagesPurgedByRetention)
                        .Target(AuditTargets.Message, null, "Retention")
                        .With("trigger", trigger)
                        .With("requestedBy", requestedBy)
                        .With("deletedByAge", result.MessagesDeletedByAge)
                        .With("deletedByStorageLimit", result.MessagesDeletedByStorage)
                        .With("deletedByCountLimit", result.MessagesDeletedByCountLimit)
                        .With("retentionDays", messageDays)
                        .With("storageLimitMb", current.MessageRetentionMaxStorageMb)
                        .With("messagesToKeepPerMailbox", current.NumberOfMessagesToKeep));
                }

                result.AuditEventsDeleted = await PurgeAuditAsync(db, current, trigger, requestedBy, result.StartedAt, cancellationToken);
                result.MessageReadEventsDeleted = await PurgeReadLogAsync(db, current, trigger, requestedBy, result.StartedAt, cancellationToken);

                log.Information("Retention run ({trigger}): deleted {byAge} messages by age, {byStorage} by storage limit, " +
                    "{byCount} by count limit since last run, {audit} audit events; storage {bytes} bytes",
                    trigger, result.MessagesDeletedByAge, result.MessagesDeletedByStorage, result.MessagesDeletedByCountLimit,
                    result.AuditEventsDeleted, result.StorageBytes);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                result.Error = e.Message;
                log.Error(e, "Retention run ({trigger}) failed", trigger);
            }
            finally
            {
                result.FinishedAt = Now;
                status.LastRun = result;
                runLock.Release();
            }

            return result;
        }

        private DateTime Now => time.GetUtcNow().UtcDateTime;

        private async Task ApplyStorageLimitAsync(FakeSmtpDbContext db, ServerOptions current, RetentionRunResult result,
            CancellationToken cancellationToken)
        {
            result.StorageBytes = await MessageStorageBytesAsync(db, cancellationToken);
            if (current.MessageRetentionMaxStorageMb <= 0)
            {
                result.StorageLimitBytes = null;
                return;
            }

            long limit = Math.Min(current.MessageRetentionMaxStorageMb, RetentionSettings.MaxStorageMb) * 1024L * 1024L;
            result.StorageLimitBytes = limit;
            bool wasOver = status.LastRun?.StorageOverLimit == true;

            if (result.StorageBytes > limit && current.MessageRetentionOverflowAction == RetentionOverflowAction.DeleteOldest)
            {
                long excess = result.StorageBytes - limit;
                var victims = new List<Guid>();
                long freed = 0;
                int skip = 0;
                while (freed < excess)
                {
                    var page = await db.Messages.AsNoTracking().OrderBy(m => m.ReceivedDate).ThenBy(m => m.Id)
                        .Select(m => new { m.Id, Size = (long)m.Data.Length })
                        .Skip(skip).Take(DeleteBatchSize).ToListAsync(cancellationToken);
                    if (page.Count == 0)
                    {
                        break;
                    }

                    foreach (var item in page)
                    {
                        victims.Add(item.Id);
                        freed += item.Size;
                        if (freed >= excess)
                        {
                            break;
                        }
                    }

                    skip += page.Count;
                }

                foreach (Guid[] batch in victims.Chunk(DeleteBatchSize))
                {
                    result.MessagesDeletedByStorage += await db.Messages.Where(m => batch.Contains(m.Id)).ExecuteDeleteAsync(cancellationToken);
                }

                result.StorageBytes = await MessageStorageBytesAsync(db, cancellationToken);
            }

            result.StorageOverLimit = result.StorageBytes > limit;
            if (result.StorageOverLimit)
            {
                log.Warning("Message storage {bytes} bytes exceeds the limit of {limit} bytes ({action})",
                    result.StorageBytes, limit, current.MessageRetentionOverflowAction);
                if (!wasOver)
                {
                    await audit.RecordAsync(AuditEntry.System(AuditActions.StorageLimitExceeded, AuditOutcome.Failure)
                        .Target(AuditTargets.Message, null, "Storage")
                        .With("storageBytes", result.StorageBytes)
                        .With("limitBytes", limit)
                        .With("overflowAction", current.MessageRetentionOverflowAction));
                }
            }
        }

        public static async Task<long> MessageStorageBytesAsync(FakeSmtpDbContext db, CancellationToken cancellationToken = default) =>
            await db.Messages.SumAsync(m => (long?)m.Data.Length, cancellationToken) ?? 0;

        private static async Task<int> DeleteMessagesAsync(FakeSmtpDbContext db, IQueryable<Guid> ids, CancellationToken cancellationToken)
        {
            int total = 0;
            while (true)
            {
                List<Guid> batch = await ids.Take(DeleteBatchSize).ToListAsync(cancellationToken);
                if (batch.Count == 0)
                {
                    return total;
                }

                int deleted = await db.Messages.Where(m => batch.Contains(m.Id)).ExecuteDeleteAsync(cancellationToken);
                total += deleted;
                if (deleted == 0)
                {
                    return total;
                }
            }
        }

        /// <summary>
        /// Usuwa wpisy audytu starsze niż <c>AuditRetentionDays</c>. Bramka triggera jest otwierana i zamykana w tej samej
        /// transakcji co usunięcie i wpis <c>audit.retention_purged</c>, więc z zewnątrz nigdy nie jest widoczna jako otwarta.
        /// </summary>
        private async Task<int> PurgeAuditAsync(FakeSmtpDbContext db, ServerOptions current, string trigger, string requestedBy, DateTime now,
            CancellationToken cancellationToken)
        {
            int days = RetentionSettings.EffectiveAuditDays(current);
            if (days <= 0)
            {
                return 0;
            }

            DateTime cutoff = now.AddDays(-days);
            if (!await db.AuditEvents.AnyAsync(e => e.Timestamp < cutoff, cancellationToken))
            {
                return 0;
            }

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.Database.ExecuteSqlRawAsync("UPDATE \"AuditPurgeGate\" SET \"IsOpen\" = 1 WHERE \"Id\" = 1", cancellationToken);
            DateTime? oldest = await db.AuditEvents.Where(e => e.Timestamp < cutoff).MinAsync(e => (DateTime?)e.Timestamp, cancellationToken);
            int deleted = await db.AuditEvents.Where(e => e.Timestamp < cutoff).ExecuteDeleteAsync(cancellationToken);
            await db.Database.ExecuteSqlRawAsync("UPDATE \"AuditPurgeGate\" SET \"IsOpen\" = 0 WHERE \"Id\" = 1", cancellationToken);

            AuditEvent row = AuditLog.CreateSystemRow(AuditEntry.System(AuditActions.AuditPurgedByRetention)
                .Target(AuditTargets.AuditLog, "audit", "Audit log")
                .With("trigger", trigger)
                .With("requestedBy", requestedBy)
                .With("deleted", deleted)
                .With("retentionDays", days)
                .With("cutoff", cutoff)
                .With("oldestDeleted", oldest), Now);
            db.AuditEvents.Add(row);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            fileLog?.Write(FileLog.FileLogRecord.FromAudit(row));
            return deleted;
        }

        /// <summary>ADR-088: log odczytów podlega tej samej retencji co audit log (<c>AuditRetentionDays</c>); usunięcie zostawia wpis w głównym logu.</summary>
        private async Task<int> PurgeReadLogAsync(FakeSmtpDbContext db, ServerOptions current, string trigger, string requestedBy, DateTime now,
            CancellationToken cancellationToken)
        {
            int days = RetentionSettings.EffectiveAuditDays(current);
            if (days <= 0)
            {
                return 0;
            }

            DateTime cutoff = now.AddDays(-days);
            DateTime? oldest = await db.MessageReadEvents.Where(e => e.Timestamp < cutoff).MinAsync(e => (DateTime?)e.Timestamp, cancellationToken);
            if (oldest == null)
            {
                return 0;
            }

            int deleted = await db.MessageReadEvents.Where(e => e.Timestamp < cutoff).ExecuteDeleteAsync(cancellationToken);
            AuditEvent row = AuditLog.CreateSystemRow(AuditEntry.System(AuditActions.ReadLogPurgedByRetention)
                .Target(AuditTargets.AuditLog, "message-reads", "Message read log")
                .With("trigger", trigger)
                .With("requestedBy", requestedBy)
                .With("deleted", deleted)
                .With("retentionDays", days)
                .With("cutoff", cutoff)
                .With("oldestDeleted", oldest), Now);
            db.AuditEvents.Add(row);
            await db.SaveChangesAsync(cancellationToken);
            fileLog?.Write(FileLog.FileLogRecord.FromAudit(row));
            return deleted;
        }
    }

    /// <summary>Zadanie w tle: pierwszy przebieg minutę po starcie, potem co <c>RetentionCheckIntervalMinutes</c>.</summary>
    public sealed class RetentionBackgroundService : BackgroundService
    {
        public static TimeSpan InitialDelay { get; set; } = TimeSpan.FromMinutes(1);

        private readonly RetentionRunner runner;
        private readonly RetentionStatus status;
        private readonly IOptionsMonitor<ServerOptions> options;

        public RetentionBackgroundService(RetentionRunner runner, RetentionStatus status, IOptionsMonitor<ServerOptions> options)
        {
            this.runner = runner;
            this.status = status;
            this.options = options;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            TimeSpan delay = InitialDelay;
            while (!stoppingToken.IsCancellationRequested)
            {
                status.NextRunAt = DateTime.UtcNow.Add(delay);
                try
                {
                    await Task.Delay(delay, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                await runner.RunAsync("schedule", stoppingToken);
                delay = RetentionSettings.EffectiveInterval(options.CurrentValue);
            }
        }
    }
}
