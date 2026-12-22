using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Mail;

namespace Huherko.FakeSmtp.Server.Export
{
    /// <summary>Kolejka identyfikatorów zadań i rejestr anulowania (jeden na proces).</summary>
    public sealed class ExportQueue
    {
        private readonly Channel<Guid> channel = Channel.CreateUnbounded<Guid>();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, CancellationTokenSource> running = new();

        public void Enqueue(Guid jobId) => channel.Writer.TryWrite(jobId);

        public ChannelReader<Guid> Reader => channel.Reader;

        public CancellationTokenSource Register(Guid jobId, CancellationToken stopping)
        {
            var source = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            running[jobId] = source;
            return source;
        }

        public void Unregister(Guid jobId) => running.TryRemove(jobId, out _);

        public bool Cancel(Guid jobId)
        {
            if (running.TryGetValue(jobId, out CancellationTokenSource source))
            {
                try
                {
                    source.Cancel();
                    return true;
                }
                catch (ObjectDisposedException)
                {
                    return false; // S11-028: the export ended between the lookup and this call
                }
            }

            return false;
        }
    }

    public interface IExportJobService
    {
        Task<ExportServiceResult<ExportJobView>> CreateAsync(Guid userId, ExportJobRequest request, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<ExportJobView>> ListAsync(Guid userId, CancellationToken cancellationToken = default);

        Task<ExportJobView> GetAsync(Guid userId, Guid jobId, CancellationToken cancellationToken = default);

        /// <summary>Anuluje zadanie w toku albo usuwa zakończone (wraz z plikiem). Null, gdy to nie zadanie wywołującego.</summary>
        Task<ExportJobView> CancelOrDeleteAsync(Guid userId, Guid jobId, CancellationToken cancellationToken = default);

        /// <summary>Otwiera gotowy plik wyłącznie dla właściciela zadania.</summary>
        Task<(System.IO.Stream Stream, string FileName, string ContentType)?> OpenDownloadAsync(Guid userId, Guid jobId, CancellationToken cancellationToken = default);

        Task<ExportFormats> GetPermissionsAsync(Guid userId, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<ExportTemplateView>> ListTemplatesAsync(Guid userId, CancellationToken cancellationToken = default);

        Task<ExportServiceResult<ExportTemplateView>> SaveTemplateAsync(Guid userId, bool isAdministrator, Guid? templateId, ExportTemplateInput input, CancellationToken cancellationToken = default);

        Task<bool> DeleteTemplateAsync(Guid userId, bool isAdministrator, Guid templateId, CancellationToken cancellationToken = default);
    }

    /// <summary>ADR-064: tworzenie, odczyt i zarządzanie zadaniami eksportu oraz szablonami. Zadania wykonuje <see cref="ExportRunner"/>.</summary>
    public sealed class ExportJobService : IExportJobService
    {
        public const int MaxTemplatesPerUser = 100;

        /// <summary>S11-010: jobs of one user that wait or run at the same time. Without a limit one account could fill the queue and the disk.</summary>
        public const int MaxActiveJobsPerUser = 20;
        private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

        private readonly FakeSmtpDbContext db;
        private readonly ExportQueue queue;
        private readonly ExportFileStore store;
        private readonly IAuditLog audit;
        private readonly TimeProvider clock;

        public ExportJobService(FakeSmtpDbContext db, ExportQueue queue, ExportFileStore store, IAuditLog audit = null, TimeProvider clock = null)
        {
            this.db = db;
            this.queue = queue;
            this.store = store;
            this.audit = audit ?? NullAuditLog.Instance;
            this.clock = clock ?? TimeProvider.System;
        }

        private DateTime UtcNow => clock.GetUtcNow().UtcDateTime;

        public Task<ExportFormats> GetPermissionsAsync(Guid userId, CancellationToken cancellationToken = default) =>
            ExportPermissions.LoadAsync(db, userId, cancellationToken);

        public async Task<ExportServiceResult<ExportJobView>> CreateAsync(Guid userId, ExportJobRequest request, CancellationToken cancellationToken = default)
        {
            if (request == null)
            {
                return ExportServiceResult<ExportJobView>.Invalid("Request body is required.");
            }

            if (request.TemplateId.HasValue)
            {
                ExportTemplate template = await db.ExportTemplates.AsNoTracking()
                    .SingleOrDefaultAsync(t => t.Id == request.TemplateId && (t.UserId == null || t.UserId == userId), cancellationToken);
                if (template == null)
                {
                    return ExportServiceResult<ExportJobView>.NotFound();
                }

                Apply(template, request);
            }

            ExportFormats format = ExportFormatNames.Parse(request.Format);
            if (format == ExportFormats.None || format == ExportFormats.OtherUsers)
            {
                return ExportServiceResult<ExportJobView>.Invalid("Unknown export format. Use eml, msg, pst, pdf, csv or xlsx.");
            }

            ExportFormats effective = await ExportPermissions.LoadAsync(db, userId, cancellationToken);
            if (!ExportPermissions.Allows(effective, format))
            {
                await DeniedAsync(userId, format, "format");
                return ExportServiceResult<ExportJobView>.Forbidden("You do not have the " + ExportFormatNames.ToNames(format)[0] + " permission.");
            }

            Guid scopeUser = request.TargetUserId ?? userId;
            if (scopeUser != userId)
            {
                if (!ExportPermissions.Allows(effective, ExportFormats.OtherUsers))
                {
                    await DeniedAsync(userId, format, "other_users");
                    return ExportServiceResult<ExportJobView>.Forbidden("You do not have the EXPORT_OTHER_USERS permission.");
                }

                if (!await db.AppUsers.AnyAsync(u => u.Id == scopeUser && u.IsEnabled, cancellationToken))
                {
                    return ExportServiceResult<ExportJobView>.Invalid("The selected user does not exist or is disabled.");
                }
            }

            string error = Validate(request, format);
            if (error != null)
            {
                return ExportServiceResult<ExportJobView>.Invalid(error);
            }

            int active = await db.ExportJobs.CountAsync(j => j.UserId == userId && (j.Status == ExportJobStatus.Queued || j.Status == ExportJobStatus.Running), cancellationToken);
            if (active >= MaxActiveJobsPerUser)
            {
                return ExportServiceResult<ExportJobView>.Invalid("You already have " + active + " exports that wait or run. Wait until one finishes or cancel it.");
            }

            var job = new ExportJob
            {
                UserId = userId,
                ScopeUserId = scopeUser,
                Format = ExportFormatNames.Extension(format) == "zip" ? (format == ExportFormats.Eml ? "eml" : "msg") : ExportFormatNames.Extension(format),
                Status = ExportJobStatus.Queued,
                RequestJson = JsonSerializer.Serialize(request),
                CreatedAt = UtcNow,
            };
            db.ExportJobs.Add(job);
            await db.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync(new AuditEntry(AuditActions.ExportCreated)
                .Target(AuditTargets.ExportJob, job.Id, job.Format)
                .With("format", job.Format)
                .With("mode", (request.Mode ?? "selected").ToLowerInvariant())
                .With("otherUser", scopeUser != userId));
            queue.Enqueue(job.Id);
            return ExportServiceResult<ExportJobView>.Ok(ToView(job));
        }

        private static string Validate(ExportJobRequest request, ExportFormats format)
        {
            string mode = (request.Mode ?? "selected").ToLowerInvariant();
            request.Mode = mode;
            if (mode != "selected" && mode != "folders" && mode != "search" && mode != "all")
            {
                return "Mode must be selected, folders, search or all.";
            }

            if (mode == "selected" && (request.MessageIds == null || request.MessageIds.Length == 0))
            {
                return "Select at least one message.";
            }

            if (mode == "folders" && (request.Folders == null || request.Folders.Length == 0))
            {
                return "Select at least one folder.";
            }

            if (request.DateFrom.HasValue && request.DateTo.HasValue && request.DateFrom > request.DateTo)
            {
                return "The start of the date range is after its end.";
            }

            if (request.MessageIds != null && request.MessageIds.Length > 100000)
            {
                return "Too many message ids.";
            }

            if ((format == ExportFormats.Csv || format == ExportFormats.Xlsx) && !ExportColumns.TryResolve(request.Columns, out _, out string columnError))
            {
                return columnError;
            }

            if (request.Options != null)
            {
                string[] allowed = { "delimiter", "bom", "header", "sheetPerFolder", "headers", "pdfMode", "orientation", "messageId", "folder", "exportDate", "pageNumbers", "titlePage", "toc", "attachments", "pstMaxSizeMb" };
                foreach (var option in request.Options)
                {
                    if (!allowed.Contains(option.Key, StringComparer.OrdinalIgnoreCase))
                    {
                        return "Unknown option '" + option.Key + "'.";
                    }
                }

                if (request.Options.TryGetValue("delimiter", out string d) && d != "comma" && d != "semicolon")
                {
                    return "Option delimiter must be comma or semicolon.";
                }

                if (request.Options.TryGetValue("pstMaxSizeMb", out string pstSize) && (!int.TryParse(pstSize, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int pstMb) || pstMb < 50 || pstMb > 40000))
                {
                    return "Option pstMaxSizeMb must be a number between 50 and 40000.";
                }

                foreach (var choice in new (string Key, string[] Values)[] { ("pdfMode", new[] { "combined", "zip" }), ("orientation", new[] { "portrait", "landscape" }), ("attachments", new[] { "list", "embed", "none" }) })
                {
                    if (request.Options.TryGetValue(choice.Key, out string value) && !choice.Values.Contains(value, StringComparer.OrdinalIgnoreCase))
                    {
                        return "Option " + choice.Key + " must be " + string.Join(", ", choice.Values) + ".";
                    }
                }
            }

            return null;
        }

        private async Task DeniedAsync(Guid userId, ExportFormats format, string reason) =>
            await audit.RecordAsync(new AuditEntry(AuditActions.ExportDenied, AuditOutcome.Denied)
                .Actor(userId, null)
                .With("format", ExportFormatNames.Extension(format))
                .With("reason", reason));

        private static void Apply(ExportTemplate template, ExportJobRequest request)
        {
            ExportTemplateSettings s = JsonSerializer.Deserialize<ExportTemplateSettings>(template.SettingsJson, Json) ?? new ExportTemplateSettings();
            request.Format ??= template.Format;
            request.Columns ??= s.Columns;
            request.Options ??= s.Options;
            request.Folders ??= s.Folders;
            request.SearchTerms ??= s.SearchTerms;
            request.DateFrom ??= s.DateFrom;
            request.DateTo ??= s.DateTo;
            if (s.IncludeSubfolders)
            {
                request.IncludeSubfolders = true;
            }
        }

        private sealed class ExportTemplateSettings
        {
            public string[] Columns { get; set; }

            public Dictionary<string, string> Options { get; set; }

            public string[] Folders { get; set; }

            public bool IncludeSubfolders { get; set; }

            public string SearchTerms { get; set; }

            public DateTime? DateFrom { get; set; }

            public DateTime? DateTo { get; set; }
        }

        public async Task<IReadOnlyList<ExportJobView>> ListAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            List<ExportJob> jobs = await db.ExportJobs.AsNoTracking().Where(j => j.UserId == userId).OrderByDescending(j => j.CreatedAt).Take(50).ToListAsync(cancellationToken);
            return jobs.Select(ToView).ToList();
        }

        public async Task<ExportJobView> GetAsync(Guid userId, Guid jobId, CancellationToken cancellationToken = default)
        {
            ExportJob job = await db.ExportJobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == jobId && j.UserId == userId, cancellationToken);
            return job == null ? null : ToView(job);
        }

        public async Task<ExportJobView> CancelOrDeleteAsync(Guid userId, Guid jobId, CancellationToken cancellationToken = default)
        {
            ExportJob job = await db.ExportJobs.SingleOrDefaultAsync(j => j.Id == jobId && j.UserId == userId, cancellationToken);
            if (job == null)
            {
                return null;
            }

            if (job.Status == ExportJobStatus.Queued || job.Status == ExportJobStatus.Running)
            {
                job.Status = ExportJobStatus.Cancelled;
                job.FinishedAt = UtcNow;
                await db.SaveChangesAsync(cancellationToken);
                queue.Cancel(job.Id);
                await audit.RecordAsync(new AuditEntry(AuditActions.ExportCancelled).Target(AuditTargets.ExportJob, job.Id, job.Format).With("format", job.Format));
                return ToView(job);
            }

            store.Delete(job.StoredFile);
            db.ExportJobs.Remove(job);
            await db.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync(new AuditEntry(AuditActions.ExportDeleted).Target(AuditTargets.ExportJob, job.Id, job.Format).With("format", job.Format));
            job.StoredFile = null;
            return ToView(job);
        }

        public async Task<(System.IO.Stream Stream, string FileName, string ContentType)?> OpenDownloadAsync(Guid userId, Guid jobId, CancellationToken cancellationToken = default)
        {
            ExportJob job = await db.ExportJobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == jobId && j.UserId == userId, cancellationToken);
            if (job == null || job.Status != ExportJobStatus.Completed || !store.Exists(job.StoredFile)
                || (job.ExpiresAt.HasValue && job.ExpiresAt.Value < UtcNow))
            {
                return null;
            }

            // R3-001: the file outlives the permission that created it, so the download re-checks the owner's CURRENT rights
            // (account enabled, format permission, and EXPORT_OTHER_USERS for another mailbox), like the runner does at execution time.
            ExportFormats effective = await ExportPermissions.LoadAsync(db, userId, cancellationToken);
            if (!ExportPermissions.Allows(effective, ExportFormatNames.Parse(job.Format))
                || (job.ScopeUserId != job.UserId && !ExportPermissions.Allows(effective, ExportFormats.OtherUsers)))
            {
                await DeniedAsync(userId, ExportFormatNames.Parse(job.Format), "download");
                return null;
            }

            await audit.RecordAsync(new AuditEntry(AuditActions.ExportDownloaded).Target(AuditTargets.ExportJob, job.Id, job.Format).With("format", job.Format));
            return (store.OpenRead(job.StoredFile), job.FileName, job.ContentType);
        }

        private static ExportJobView ToView(ExportJob job)
        {
            string[] messages = string.IsNullOrEmpty(job.MessagesJson) ? Array.Empty<string>() : JsonSerializer.Deserialize<string[]>(job.MessagesJson) ?? Array.Empty<string>();
            int percent = job.Status == ExportJobStatus.Completed ? 100
                : job.TotalCount <= 0 ? 0 : (int)Math.Min(99, (long)(job.ProcessedCount) * 100 / job.TotalCount);
            return new ExportJobView
            {
                Id = job.Id,
                Format = job.Format,
                Status = job.Status.ToString(),
                TotalCount = job.TotalCount,
                ProcessedCount = job.ProcessedCount,
                ErrorCount = job.ErrorCount,
                ProgressPercent = percent,
                Messages = messages,
                FileName = job.FileName,
                FileSize = job.FileSize,
                CanDownload = job.Status == ExportJobStatus.Completed && !string.IsNullOrEmpty(job.StoredFile),
                CreatedAt = job.CreatedAt,
                FinishedAt = job.FinishedAt,
                ExpiresAt = job.ExpiresAt,
            };
        }

        // ---- szablony ----

        public async Task<IReadOnlyList<ExportTemplateView>> ListTemplatesAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            List<ExportTemplate> rows = await db.ExportTemplates.AsNoTracking().Where(t => t.UserId == null || t.UserId == userId)
                .OrderBy(t => t.UserId != null).ThenBy(t => t.Name).ToListAsync(cancellationToken);
            return rows.Select(ToTemplateView).ToList();
        }

        private static ExportTemplateView ToTemplateView(ExportTemplate t)
        {
            ExportTemplateSettings s = JsonSerializer.Deserialize<ExportTemplateSettings>(t.SettingsJson, Json) ?? new ExportTemplateSettings();
            return new ExportTemplateView
            {
                Id = t.Id,
                Name = t.Name,
                Format = t.Format,
                IsGlobal = t.UserId == null,
                Columns = s.Columns,
                Options = s.Options,
                Folders = s.Folders,
                IncludeSubfolders = s.IncludeSubfolders,
                SearchTerms = s.SearchTerms,
                DateFrom = s.DateFrom,
                DateTo = s.DateTo,
            };
        }

        public async Task<ExportServiceResult<ExportTemplateView>> SaveTemplateAsync(Guid userId, bool isAdministrator, Guid? templateId, ExportTemplateInput input,
            CancellationToken cancellationToken = default)
        {
            string name = input?.Name?.Trim();
            ExportFormats format = ExportFormatNames.Parse(input?.Format);
            if (string.IsNullOrEmpty(name) || name.Length > 100)
            {
                return ExportServiceResult<ExportTemplateView>.Invalid("Name is required (up to 100 characters).");
            }

            if (format == ExportFormats.None || format == ExportFormats.OtherUsers)
            {
                return ExportServiceResult<ExportTemplateView>.Invalid("Unknown export format.");
            }

            if (input.IsGlobal && !isAdministrator)
            {
                return ExportServiceResult<ExportTemplateView>.Forbidden("Only an administrator can create global templates.");
            }

            if (!ExportColumns.TryResolve(input.Columns, out _, out string columnError))
            {
                return ExportServiceResult<ExportTemplateView>.Invalid(columnError);
            }

            ExportTemplate row;
            if (templateId.HasValue)
            {
                row = await db.ExportTemplates.SingleOrDefaultAsync(t => t.Id == templateId.Value, cancellationToken);
                if (row == null || (row.UserId == null ? !isAdministrator : row.UserId != userId))
                {
                    return ExportServiceResult<ExportTemplateView>.NotFound();
                }
            }
            else
            {
                if (!input.IsGlobal && await db.ExportTemplates.CountAsync(t => t.UserId == userId, cancellationToken) >= MaxTemplatesPerUser)
                {
                    return ExportServiceResult<ExportTemplateView>.Invalid("Template limit reached.");
                }

                row = new ExportTemplate { CreatedAt = UtcNow };
                db.ExportTemplates.Add(row);
            }

            row.UserId = input.IsGlobal ? null : userId;
            row.Name = name;
            row.Format = ExportFormatNames.Extension(format) == "zip" ? (format == ExportFormats.Eml ? "eml" : "msg") : ExportFormatNames.Extension(format);
            row.UpdatedAt = UtcNow;
            row.SettingsJson = JsonSerializer.Serialize(new ExportTemplateSettings
            {
                Columns = input.Columns,
                Options = input.Options,
                Folders = input.Folders,
                IncludeSubfolders = input.IncludeSubfolders,
                SearchTerms = input.SearchTerms,
                DateFrom = input.DateFrom,
                DateTo = input.DateTo,
            });
            await db.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync(new AuditEntry(AuditActions.ExportTemplateSaved).Target(AuditTargets.ExportTemplate, row.Id, row.Name).With("global", row.UserId == null));
            return ExportServiceResult<ExportTemplateView>.Ok(ToTemplateView(row));
        }

        public async Task<bool> DeleteTemplateAsync(Guid userId, bool isAdministrator, Guid templateId, CancellationToken cancellationToken = default)
        {
            ExportTemplate row = await db.ExportTemplates.SingleOrDefaultAsync(t => t.Id == templateId, cancellationToken);
            if (row == null || (row.UserId == null ? !isAdministrator : row.UserId != userId))
            {
                return false;
            }

            db.ExportTemplates.Remove(row);
            await db.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync(new AuditEntry(AuditActions.ExportTemplateDeleted).Target(AuditTargets.ExportTemplate, row.Id, row.Name));
            return true;
        }
    }
}
