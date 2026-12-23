using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.FileLog;
using Huherko.FakeSmtp.Server.Listeners;
using Huherko.FakeSmtp.Server.Retention;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.Server.Diagnostics
{
    public sealed class DiagnosticsReport
    {
        public DateTime GeneratedAt { get; init; }
        public ApplicationInfo Application { get; init; }
        public DatabaseInfo Database { get; init; }
        public DataInfo Data { get; init; }
        public RetentionInfo Retention { get; init; }
        public AuditInfo Audit { get; init; }

        /// <summary>ADR-093: the log files.</summary>
        public FileLogStatus FileLog { get; init; }
        public IReadOnlyList<ListenerInfo> Listeners { get; init; }
        public RelayInfo Relay { get; init; }

        /// <summary>Wykryte problemy i ryzykowne ustawienia, po jednym zdaniu.</summary>
        public IReadOnlyList<string> Warnings { get; init; }
    }

    public sealed class ApplicationInfo
    {
        public string Version { get; init; }
        public string InformationalVersion { get; init; }
        public DateTime StartedAt { get; init; }
        public long UptimeSeconds { get; init; }
        public string Framework { get; init; }
        public string OperatingSystem { get; init; }
        public string ProcessArchitecture { get; init; }
        public long WorkingSetBytes { get; init; }
        public bool SmtpRunning { get; init; }
        public bool ImapRunning { get; init; }
        public bool Pop3Running { get; init; }
    }

    public sealed class DatabaseInfo
    {
        /// <summary>Pełna ścieżka pliku albo <c>in-memory</c>.</summary>
        public string Location { get; init; }
        public bool InMemory { get; init; }
        public long? FileSizeBytes { get; init; }
        public long? WalSizeBytes { get; init; }
        public string LastMigration { get; init; }
        public int PendingMigrations { get; init; }
    }

    public sealed class DataInfo
    {
        public int Messages { get; init; }
        public int Mailboxes { get; init; }
        public long MessageStorageBytes { get; init; }
        public DateTime? OldestMessage { get; init; }
        public DateTime? NewestMessage { get; init; }
        public int Sessions { get; init; }
        public int Users { get; init; }
        public int EnabledUsers { get; init; }
        public int LockedOutUsers { get; init; }
        public int Administrators { get; init; }
        public int AccessRules { get; init; }
    }

    public sealed class RetentionInfo
    {
        public int NumberOfMessagesToKeep { get; init; }
        public int NumberOfSessionsToKeep { get; init; }
        public int MessageRetentionDays { get; init; }
        public int MessageRetentionMaxStorageMb { get; init; }
        public string OverflowAction { get; init; }
        public int AuditRetentionDays { get; init; }
        public int CheckIntervalMinutes { get; init; }
        public DateTime? NextRunAt { get; init; }
        public int PendingCountLimitDeletions { get; init; }
        public RetentionRunResult LastRun { get; init; }
    }

    public sealed class AuditInfo
    {
        public int Events { get; init; }
        public DateTime? OldestEvent { get; init; }
        public DateTime? NewestEvent { get; init; }
        public int FailedLoginsLast24h { get; init; }
        public long WriteFailuresSinceStart { get; init; }
        public DateTime? LastWriteFailureAt { get; init; }
    }

    public sealed class ListenerInfo
    {
        public string Name { get; init; }
        public string Protocol { get; init; }
        public string Endpoint { get; init; }
        public string TlsMode { get; init; }
        public string Status { get; init; }
        public string LastError { get; init; }
    }

    public sealed class RelayInfo
    {
        public bool Enabled { get; init; }
        public bool ExternalDeliveryAllowed { get; init; }
    }

    public sealed class IntegrityCheckResult
    {
        public bool Ok { get; init; }
        public IReadOnlyList<string> Messages { get; init; }
        public long DurationMs { get; init; }
    }

    /// <summary>
    /// Diagnostyka dla administratora (etap 14, ADR-034): stan procesu, bazy, danych, retencji, audytu i listenerów.
    /// Bez sekretów: żadnych haseł, tokenów, certyfikatów ani treści wiadomości.
    /// </summary>
    public sealed class DiagnosticsService
    {
        private readonly FakeSmtpDbContext db;
        private readonly IOptionsMonitor<ServerOptions> serverOptions;
        private readonly IOptionsMonitor<RelayOptions> relayOptions;
        private readonly RetentionStatus retentionStatus;
        private readonly IAuditLog audit;
        private readonly ListenerManager listeners;
        private readonly IFakeSmtpServer smtp;
        private readonly ImapServer imap;
        private readonly Pop3.Pop3Server pop3;
        private readonly TimeProvider time;
        private readonly FileLogService fileLog;

        public DiagnosticsService(FakeSmtpDbContext db, IOptionsMonitor<ServerOptions> serverOptions, IOptionsMonitor<RelayOptions> relayOptions,
            RetentionStatus retentionStatus, IAuditLog audit, ListenerManager listeners = null, IFakeSmtpServer smtp = null,
            ImapServer imap = null, Pop3.Pop3Server pop3 = null, TimeProvider time = null, FileLogService fileLog = null)
        {
            this.db = db;
            this.serverOptions = serverOptions;
            this.relayOptions = relayOptions;
            this.retentionStatus = retentionStatus;
            this.audit = audit;
            this.listeners = listeners;
            this.smtp = smtp;
            this.imap = imap;
            this.pop3 = pop3;
            this.time = time ?? TimeProvider.System;
            this.fileLog = fileLog;
        }

        public async Task<DiagnosticsReport> GetReportAsync(CancellationToken cancellationToken = default)
        {
            DateTime now = time.GetUtcNow().UtcDateTime;
            ServerOptions options = serverOptions.CurrentValue;
            RelayOptions relay = relayOptions.CurrentValue;
            var warnings = new List<string>();

            var process = Process.GetCurrentProcess();
            DateTime startedAt = process.StartTime.ToUniversalTime();
            var assembly = Assembly.GetExecutingAssembly();
            var application = new ApplicationInfo
            {
                Version = assembly.GetName().Version?.ToString(),
                InformationalVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
                StartedAt = startedAt,
                UptimeSeconds = (long)Math.Max(0, (now - startedAt).TotalSeconds),
                Framework = RuntimeInformation.FrameworkDescription,
                OperatingSystem = RuntimeInformation.OSDescription,
                ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
                WorkingSetBytes = process.WorkingSet64,
                SmtpRunning = smtp?.IsRunning ?? false,
                ImapRunning = imap?.IsRunning ?? false,
                Pop3Running = pop3?.IsRunning ?? false,
            };

            DatabaseInfo database = DescribeDatabase();
            if (database.PendingMigrations > 0)
            {
                warnings.Add($"{database.PendingMigrations} database migrations are pending.");
            }

            var dates = await db.Messages.GroupBy(_ => 1)
                .Select(g => new { Oldest = g.Min(m => (DateTime?)m.ReceivedDate), Newest = g.Max(m => (DateTime?)m.ReceivedDate) })
                .FirstOrDefaultAsync(cancellationToken);
            var data = new DataInfo
            {
                Messages = await db.Messages.CountAsync(cancellationToken),
                Mailboxes = await db.Mailboxes.CountAsync(cancellationToken),
                MessageStorageBytes = await RetentionRunner.MessageStorageBytesAsync(db, cancellationToken),
                OldestMessage = dates?.Oldest,
                NewestMessage = dates?.Newest,
                Sessions = await db.Sessions.CountAsync(cancellationToken),
                Users = await db.AppUsers.CountAsync(cancellationToken),
                EnabledUsers = await db.AppUsers.CountAsync(u => u.IsEnabled, cancellationToken),
                LockedOutUsers = await db.AppUsers.CountAsync(u => u.LockoutEnd != null && u.LockoutEnd > now, cancellationToken),
                Administrators = await db.AppUsers.CountAsync(u => u.RoleId == Role.AdministratorId && u.IsEnabled, cancellationToken),
                AccessRules = await db.AccessRules.CountAsync(cancellationToken),
            };
            if (data.LockedOutUsers > 0)
            {
                warnings.Add($"{data.LockedOutUsers} account(s) are locked out after failed logins.");
            }

            RetentionRunResult lastRun = retentionStatus.LastRun;
            var retention = new RetentionInfo
            {
                NumberOfMessagesToKeep = options.NumberOfMessagesToKeep,
                NumberOfSessionsToKeep = options.NumberOfSessionsToKeep,
                MessageRetentionDays = RetentionSettings.EffectiveMessageDays(options),
                MessageRetentionMaxStorageMb = options.MessageRetentionMaxStorageMb,
                OverflowAction = options.MessageRetentionOverflowAction.ToString(),
                AuditRetentionDays = RetentionSettings.EffectiveAuditDays(options),
                CheckIntervalMinutes = (int)RetentionSettings.EffectiveInterval(options).TotalMinutes,
                NextRunAt = retentionStatus.NextRunAt,
                PendingCountLimitDeletions = retentionStatus.PendingCountTrimmed,
                LastRun = lastRun,
            };
            if (options.MessageRetentionMaxStorageMb > 0 && data.MessageStorageBytes > options.MessageRetentionMaxStorageMb * 1024L * 1024L)
            {
                warnings.Add(options.MessageRetentionOverflowAction == RetentionOverflowAction.WarnOnly
                    ? "Message storage exceeds the configured limit (warning only, nothing is deleted)."
                    : "Message storage exceeds the configured limit; the oldest messages will be deleted at the next retention run.");
            }

            if (lastRun?.Error != null)
            {
                warnings.Add("The last retention run failed: " + lastRun.Error);
            }

            DateTime dayAgo = now.AddDays(-1);
            var auditDates = await db.AuditEvents.GroupBy(_ => 1)
                .Select(g => new { Oldest = g.Min(e => (DateTime?)e.Timestamp), Newest = g.Max(e => (DateTime?)e.Timestamp) })
                .FirstOrDefaultAsync(cancellationToken);
            var auditLog = audit as AuditLog;
            var auditInfo = new AuditInfo
            {
                Events = await db.AuditEvents.CountAsync(cancellationToken),
                OldestEvent = auditDates?.Oldest,
                NewestEvent = auditDates?.Newest,
                FailedLoginsLast24h = await db.AuditEvents.CountAsync(e => e.Timestamp >= dayAgo
                    && (e.Action == AuditActions.LoginFailed || e.Action == AuditActions.LoginRejectedLockedOut), cancellationToken),
                WriteFailuresSinceStart = auditLog?.FailureCount ?? 0,
                LastWriteFailureAt = auditLog?.LastFailureAt,
            };
            if (auditInfo.WriteFailuresSinceStart > 0)
            {
                warnings.Add($"{auditInfo.WriteFailuresSinceStart} audit event(s) could not be saved since start (see the server log).");
            }

            FileLogStatus fileLogStatus = fileLog?.GetStatus();
            if (fileLogStatus?.Error != null)
            {
                warnings.Add("Log files cannot be written: " + fileLogStatus.Error);
            }

            if (fileLogStatus?.EventsDropped > 0)
            {
                warnings.Add($"{fileLogStatus.EventsDropped} event(s) since start are missing in the log files, because they could not be written in time.");
            }

            var listenerInfos = new List<ListenerInfo>();
            if (listeners != null)
            {
                foreach (ListenerState state in await listeners.GetStatesAsync())
                {
                    listenerInfos.Add(new ListenerInfo
                    {
                        Name = state.Name,
                        Protocol = state.Protocol,
                        Endpoint = $"{state.BindAddress}:{state.Port}",
                        TlsMode = state.TlsMode,
                        Status = state.Status,
                        LastError = state.LastError,
                    });
                    if (state.Enabled && PlaintextMailListenerCheck.AcceptsPlaintextPasswordsFromNetwork(state.Protocol,
                            state.BindAddress, state.TlsMode, state.IsDefault, options))
                    {
                        // O5 (ADR-041): hasła kont (te same co do panelu) otwartym tekstem w sieci.
                        warnings.Add(PlaintextMailListenerCheck.Warning(state.Protocol, state.Name, state.BindAddress, state.Port));
                    }

                    if (!string.IsNullOrEmpty(state.LastError) && state.Enabled)
                    {
                        warnings.Add($"Listener {state.Name} ({state.Protocol} {state.BindAddress}:{state.Port}) reported an error: {state.LastError}");
                    }
                }
            }

            if (relay.Enabled)
            {
                warnings.Add("External relay and delivery are enabled.");
            }

            if (options.ImapAllowAnonymous)
            {
                warnings.Add("Anonymous IMAP access is enabled (ImapAllowAnonymous).");
            }

            if (options.Pop3AllowAnonymous)
            {
                warnings.Add("Anonymous POP3 access is enabled (Pop3AllowAnonymous).");
            }

            int legacySmtpPasswords = options.Users?.Count(u => !string.IsNullOrEmpty(u?.Password)) ?? 0;
            if (legacySmtpPasswords > 0)
            {
                // O3 (ADR-040): hasła z ServerOptions.Users leżą jawnym tekstem w pliku ustawień.
                warnings.Add($"{legacySmtpPasswords} legacy SMTP AUTH user(s) in ServerOptions.Users have plaintext passwords in the settings file; import them as database accounts (Access > Users > Import legacy SMTP users) and remove these entries.");
            }

            if (RetentionSettings.EffectiveAuditDays(options) == 0)
            {
                warnings.Add("Audit log retention is disabled; the audit log grows without limit.");
            }

            return new DiagnosticsReport
            {
                GeneratedAt = now,
                Application = application,
                Database = database,
                Data = data,
                Retention = retention,
                Audit = auditInfo,
                FileLog = fileLogStatus,
                Listeners = listenerInfos,
                Relay = new RelayInfo { Enabled = relay.Enabled, ExternalDeliveryAllowed = relay.IsExternalDeliveryAllowed },
                Warnings = warnings,
            };
        }

        private DatabaseInfo DescribeDatabase()
        {
            string dataSource = null;
            try
            {
                dataSource = new SqliteConnectionStringBuilder(db.Database.GetConnectionString()).DataSource;
            }
            catch (Exception)
            {
                // Inny dostawca w testach: bez ścieżki.
            }

            bool inMemory = string.IsNullOrEmpty(dataSource) || dataSource == ":memory:"
                || db.Database.GetConnectionString()?.Contains("mode=memory", StringComparison.OrdinalIgnoreCase) == true;
            long? size = null, wal = null;
            if (!inMemory && File.Exists(dataSource))
            {
                size = new FileInfo(dataSource).Length;
                string walPath = dataSource + "-wal";
                wal = File.Exists(walPath) ? new FileInfo(walPath).Length : 0;
            }

            return new DatabaseInfo
            {
                Location = inMemory ? "in-memory" : Path.GetFullPath(dataSource),
                InMemory = inMemory,
                FileSizeBytes = size,
                WalSizeBytes = wal,
                LastMigration = db.Database.GetAppliedMigrations().LastOrDefault(),
                PendingMigrations = db.Database.GetPendingMigrations().Count(),
            };
        }

        /// <summary><c>PRAGMA quick_check</c>: spójność pliku bazy (bez pełnego sprawdzenia indeksów).</summary>
        public async Task<IntegrityCheckResult> QuickCheckAsync(CancellationToken cancellationToken = default)
        {
            var stopwatch = Stopwatch.StartNew();
            var messages = new List<string>();
            var connection = db.Database.GetDbConnection();
            bool opened = false;
            if (connection.State != System.Data.ConnectionState.Open)
            {
                await connection.OpenAsync(cancellationToken);
                opened = true;
            }

            try
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA quick_check(20);";
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    messages.Add(reader.GetString(0));
                }
            }
            finally
            {
                if (opened)
                {
                    await connection.CloseAsync();
                }
            }

            return new IntegrityCheckResult
            {
                Ok = messages.Count == 1 && messages[0] == "ok",
                Messages = messages,
                DurationMs = stopwatch.ElapsedMilliseconds,
            };
        }
    }
}
