using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Linq.Expressions;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LinqKit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Mail;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Server.Transfer;

namespace Huherko.FakeSmtp.Server.Export
{
    /// <summary>
    /// ADR-064: wykonuje jedno zadanie eksportu. Uprawnienia i zakres są sprawdzane od nowa przy starcie zadania i dla każdej
    /// porcji wiadomości (cofnięty dostęp zatrzymuje eksport, wiadomość usunięta w trakcie jest pomijana i liczona jako błąd).
    /// Do audytu i do komunikatów o błędach nie trafia treść wiadomości.
    /// </summary>
    public sealed class ExportRunner
    {
        public const int BatchSize = 100;
        public const int MaxStoredMessages = 50;
        private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

        private readonly FakeSmtpDbContext db;
        private readonly IMessageAccessService access;
        private readonly IMessageExportService messageExport;
        private readonly IUserFolderService folders;
        private readonly IAuditLog audit;
        private readonly ExportFileStore store;
        private readonly IOptionsMonitor<ServerOptions> options;
        private readonly TimeProvider clock;
        private readonly ILogger<ExportRunner> logger;

        public ExportRunner(FakeSmtpDbContext db, IMessageAccessService access, IMessageExportService messageExport, IUserFolderService folders,
            IAuditLog audit, ExportFileStore store, IOptionsMonitor<ServerOptions> options, TimeProvider clock = null, ILogger<ExportRunner> logger = null)
        {
            this.db = db;
            this.access = access;
            this.messageExport = messageExport;
            this.folders = folders;
            this.audit = audit ?? NullAuditLog.Instance;
            this.store = store;
            this.options = options;
            this.clock = clock ?? TimeProvider.System;
            this.logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<ExportRunner>.Instance;
        }

        private DateTime UtcNow => clock.GetUtcNow().UtcDateTime;

        private sealed class Item
        {
            public Guid Id { get; init; }

            public string Folder { get; set; }

            public DateTime Received { get; init; }
        }

        public async Task RunAsync(Guid jobId, CancellationToken cancellationToken)
        {
            ExportJob job = await db.ExportJobs.SingleOrDefaultAsync(j => j.Id == jobId, cancellationToken);
            if (job == null || job.Status != ExportJobStatus.Queued)
            {
                return;
            }

            job.Status = ExportJobStatus.Running;
            job.StartedAt = UtcNow;
            await db.SaveChangesAsync(cancellationToken);

            var problems = new List<string>();
            try
            {
                await ExecuteAsync(job, problems, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                store.DiscardPart(job.Id);
                job.Status = ExportJobStatus.Cancelled;
                job.FinishedAt = UtcNow;
                problems.Add("The export was cancelled.");
            }
            catch (ExportAbortException abort)
            {
                store.DiscardPart(job.Id);
                job.Status = ExportJobStatus.Failed;
                job.FinishedAt = UtcNow;
                problems.Add(abort.Message);
            }
            catch (Exception e)
            {
                // S11-010: every exception ends the job. A type that was not listed here used to leave the job in "Running" until a restart.
                logger.LogError("Export job {JobId} failed ({Error})", job.Id, e.GetType().Name);
                store.DiscardPart(job.Id);
                job.Status = ExportJobStatus.Failed;
                job.FinishedAt = UtcNow;
                problems.Add("The export failed because of a server error.");
            }

            job.MessagesJson = JsonSerializer.Serialize(problems.Take(MaxStoredMessages).ToArray());
            await db.SaveChangesAsync(CancellationToken.None);
            await RecordAuditAsync(job);
        }

        private sealed class ExportAbortException : Exception
        {
            public ExportAbortException(string message)
                : base(message)
            {
            }
        }

        private async Task RecordAuditAsync(ExportJob job)
        {
            string name = await db.AppUsers.AsNoTracking().Where(u => u.Id == job.UserId).Select(u => u.UserName).SingleOrDefaultAsync();
            ExportJobRequest request = null;
            try
            {
                request = JsonSerializer.Deserialize<ExportJobRequest>(job.RequestJson, Json);
            }
            catch (JsonException)
            {
                // a damaged request is recorded without its mode
            }

            string action = job.Status == ExportJobStatus.Completed ? AuditActions.ExportCompleted
                : job.Status == ExportJobStatus.Cancelled ? AuditActions.ExportCancelled : AuditActions.ExportFailed;
            await audit.RecordAsync(new AuditEntry(action, job.Status == ExportJobStatus.Completed ? AuditOutcome.Success : AuditOutcome.Failure)
                .Actor(job.UserId, name)
                .Target(AuditTargets.ExportJob, job.Id, job.Format)
                .With("format", job.Format)
                .With("mode", request?.Mode)
                .With("messages", job.ProcessedCount)
                .With("errors", job.ErrorCount)
                .With("scopeUserId", job.ScopeUserId == job.UserId ? null : job.ScopeUserId.ToString()));
        }

        private async Task ExecuteAsync(ExportJob job, List<string> problems, CancellationToken ct)
        {
            ExportJobRequest request = JsonSerializer.Deserialize<ExportJobRequest>(job.RequestJson, Json);
            ExportFormats format = ExportFormatNames.Parse(job.Format);

            // Uprawnienia sprawdzane przy wykonaniu zadania, nie tylko przy jego tworzeniu.
            ExportFormats effective = await ExportPermissions.LoadAsync(db, job.UserId, ct);
            if (!ExportPermissions.Allows(effective, format))
            {
                throw new ExportAbortException("You no longer have permission to export in this format.");
            }

            if (job.ScopeUserId != job.UserId && !ExportPermissions.Allows(effective, ExportFormats.OtherUsers))
            {
                throw new ExportAbortException("You no longer have permission to export another user's messages.");
            }

            AccessPrincipal principal = await access.GetPrincipalAsync(job.ScopeUserId, ct);
            if (principal.UserId == null)
            {
                throw new ExportAbortException("The account whose messages are exported is not available.");
            }

            ExportColumnsAndOptions settings = Settings(request);
            List<Item> items = await ResolveAsync(request, principal, ct);
            int max = Math.Max(1, options.CurrentValue.ExportMaxMessages);
            if (items.Count > max)
            {
                throw new ExportAbortException("The export would contain " + items.Count + " messages; the limit is " + max + ". Narrow the scope or the date range.");
            }

            // ADR-088: eksport to odczyt wiadomości; aktorem jest zlecający, a zakres może należeć do innego konta (scopeUserId w szczegółach).
            string actorName = await db.AppUsers.AsNoTracking().Where(u => u.Id == job.UserId).Select(u => u.UserName).SingleOrDefaultAsync(ct);
            await MessageReadAudit.RecordAsync(access, audit, principal, items.Select(i => i.Id).ToArray(), MessageReadAudit.Kinds.Export,
                cancellationToken: ct, actorId: job.UserId, actorName: actorName, channel: AuditChannels.Web,
                scopeUserId: job.ScopeUserId == job.UserId ? null : job.ScopeUserId);

            job.TotalCount = items.Count;
            await db.SaveChangesAsync(ct);

            Dictionary<Guid, string> folderMap = await FolderMapAsync(items, principal.UserId.Value, ct);
            foreach (Item item in items)
            {
                item.Folder ??= folderMap.TryGetValue(item.Id, out string path) ? path : "Inbox";
            }

            if (settings.Tabular.SheetPerFolder)
            {
                items = items.OrderBy(i => i.Folder, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Received).ThenBy(i => i.Id).ToList();
            }

            bool zipResult = false;
            using (FileStream output = store.CreatePart(job.Id))
            {
                if (format == ExportFormats.Csv || format == ExportFormats.Xlsx)
                {
                    await WriteTabularAsync(job, format, settings, items, principal, output, problems, ct);
                }
                else if (format == ExportFormats.Eml || format == ExportFormats.Msg)
                {
                    await WriteArchiveAsync(job, format, items, principal, output, problems, ct);
                }
                else if (format == ExportFormats.Pst)
                {
                    zipResult = await WritePstAsync(job, request, items, principal, output, problems, ct);
                }
                else if (format == ExportFormats.Pdf)
                {
                    zipResult = await WritePdfAsync(job, request, items, principal, output, problems, ct);
                }
                else
                {
                    throw new ExportAbortException("The format " + job.Format + " is not available yet.");
                }
            }

            store.Commit(job.Id);
            var info = new FileInfo(store.PathOf(ExportFileStore.StoredName(job.Id)));
            job.StoredFile = ExportFileStore.StoredName(job.Id);
            job.FileSize = info.Length;
            job.ContentType = zipResult ? "application/zip" : ExportFormatNames.ContentType(format);
            job.FileName = "export-" + UtcNow.ToString("yyyyMMdd-HHmmss") + "." + (zipResult ? "zip" : ExportFormatNames.Extension(format));
            job.Status = ExportJobStatus.Completed;
            job.FinishedAt = UtcNow;
            job.ExpiresAt = UtcNow.AddHours(Math.Max(1, options.CurrentValue.ExportRetentionHours));
            if (job.ErrorCount > 0)
            {
                problems.Insert(0, job.ErrorCount + " message(s) could not be exported.");
            }
        }

        private sealed class ExportColumnsAndOptions
        {
            public List<ExportColumn> Columns { get; init; }

            public TabularOptions Tabular { get; init; }
        }

        private static ExportColumnsAndOptions Settings(ExportJobRequest request)
        {
            ExportColumns.TryResolve(request.Columns, out List<ExportColumn> columns, out _);
            return new ExportColumnsAndOptions { Columns = columns, Tabular = TabularOptions.From(request.Options) };
        }

        private async Task<List<Item>> ResolveAsync(ExportJobRequest request, AccessPrincipal principal, CancellationToken ct)
        {
            Guid userId = principal.UserId.Value;
            IQueryable<Message> scoped = access.ApplyScope(db.Messages.AsNoTracking(), principal);
            if (request.DateFrom.HasValue)
            {
                DateTime from = request.DateFrom.Value.ToUniversalTime();
                scoped = scoped.Where(m => m.ReceivedDate >= from);
            }

            if (request.DateTo.HasValue)
            {
                DateTime to = request.DateTo.Value.ToUniversalTime();
                scoped = scoped.Where(m => m.ReceivedDate <= to);
            }

            int cap = Math.Max(1, options.CurrentValue.ExportMaxMessages) + 1;
            string mode = (request.Mode ?? "selected").ToLowerInvariant();
            var items = new List<Item>();
            if (mode == "selected")
            {
                Guid[] wanted = (request.MessageIds ?? Array.Empty<Guid>()).Distinct().ToArray();
                foreach (Guid[] chunk in Chunks(wanted, 500))
                {
                    items.AddRange((await scoped.Where(m => chunk.Contains(m.Id)).Select(m => new { m.Id, m.ReceivedDate }).ToListAsync(ct))
                        .Select(m => new Item { Id = m.Id, Received = m.ReceivedDate }));
                }

                return items.OrderBy(i => i.Received).ThenBy(i => i.Id).ToList();
            }

            if (mode == "folders")
            {
                IReadOnlyList<UserFolderView> views = await folders.ListAsync(userId, ct);
                var seen = new HashSet<Guid>();
                foreach (string requested in request.Folders ?? Array.Empty<string>())
                {
                    UserFolder root = await folders.ResolveAsync(userId, requested, ct);
                    if (root == null)
                    {
                        throw new ExportAbortException("Folder '" + requested + "' does not exist.");
                    }

                    string rootPath = views.First(v => v.Id == root.Id).Path;
                    var targets = new List<(string Path, Guid Id)> { (rootPath, root.Id) };
                    if (request.IncludeSubfolders)
                    {
                        targets.AddRange(views.Where(v => v.Path.StartsWith(rootPath + "/", StringComparison.OrdinalIgnoreCase)).Select(v => (v.Path, v.Id)));
                    }

                    foreach ((string path, Guid id) in targets)
                    {
                        if (!seen.Add(id))
                        {
                            continue;
                        }

                        UserFolder folder = await db.UserFolders.AsNoTracking().SingleAsync(f => f.Id == id, ct);
                        var rows = await scoped.Where(MessagesRepository.InUserFolder(userId, folder))
                            .OrderBy(m => m.ReceivedDate).ThenBy(m => m.Id).Select(m => new { m.Id, m.ReceivedDate }).Take(cap).ToListAsync(ct);
                        items.AddRange(rows.Select(r => new Item { Id = r.Id, Received = r.ReceivedDate, Folder = path }));
                        if (items.Count >= cap)
                        {
                            return items;
                        }
                    }
                }

                return items;
            }

            if (mode == "search")
            {
                if (request.Search != null)
                {
                    if (!request.Search.TryBuildPredicate(principal, out Expression<Func<Message, bool>> filter, out IDictionary<string, string[]> errors))
                    {
                        throw new ExportAbortException("The search criteria are invalid: " + string.Join(", ", errors.Keys) + ".");
                    }

                    if (filter != null)
                    {
                        scoped = scoped.Where(filter);
                    }
                }

                if (!string.IsNullOrWhiteSpace(request.SearchTerms))
                {
                    scoped = scoped.Where(TextFilter(request.SearchTerms.ToLowerInvariant(), principal));
                }
            }
            else if (mode != "all")
            {
                throw new ExportAbortException("Unknown export mode '" + request.Mode + "'.");
            }

            var found = await scoped.OrderBy(m => m.ReceivedDate).ThenBy(m => m.Id).Select(m => new { m.Id, m.ReceivedDate }).Take(cap).ToListAsync(ct);
            return found.Select(r => new Item { Id = r.Id, Received = r.ReceivedDate }).ToList();
        }

        private static Expression<Func<Message, bool>> TextFilter(string term, AccessPrincipal principal)
        {
            Expression<Func<Message, bool>> text = m =>
                m.Subject.ToLower().Contains(term) || m.From.ToLower().Contains(term)
                || (m.MimeMetadata != null && m.MimeMetadata.ToLower().Contains(term))
                || (m.BodyText != null && m.BodyText.ToLower().Contains(term));
            return principal.CanViewAllRecipients
                ? text.Or(m => m.To.ToLower().Contains(term) || (m.DeliveredTo != null && m.DeliveredTo.ToLower().Contains(term)))
                : text.Or(RecipientVisibility.VisibleRecipientContains(principal, term, deliveredOnly: false));
        }

        private static IEnumerable<T[]> Chunks<T>(T[] source, int size)
        {
            for (int i = 0; i < source.Length; i += size)
            {
                yield return source.Skip(i).Take(size).ToArray();
            }
        }

        /// <summary>Ścieżka folderu użytkownika dla każdej wiadomości: własne umieszczenie, a bez niego Odebrane (Wysłane dla wiadomości z folderu Sent).</summary>
        private async Task<Dictionary<Guid, string>> FolderMapAsync(List<Item> items, Guid userId, CancellationToken ct)
        {
            List<UserFolder> all = UserFolderResolver.LoadEnsured(db, userId);
            Dictionary<Guid, string> paths = UserFolderResolver.Paths(all).ToDictionary(p => p.Folder.Id, p => p.Path);
            string inbox = paths[all.First(f => f.Kind == UserFolderKind.Inbox).Id];
            string sent = paths[all.First(f => f.Kind == UserFolderKind.Sent).Id];
            var result = new Dictionary<Guid, string>();
            foreach (Guid[] chunk in Chunks(items.Where(i => i.Folder == null).Select(i => i.Id).ToArray(), 500))
            {
                var links = await db.UserMessageFolders.AsNoTracking().Where(l => l.UserId == userId && chunk.Contains(l.MessageId))
                    .Select(l => new { l.MessageId, l.FolderId }).ToListAsync(ct);
                foreach (var group in links.GroupBy(l => l.MessageId))
                {
                    result[group.Key] = string.Join("; ", group.Select(l => paths.TryGetValue(l.FolderId, out string p) ? p : inbox).OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
                }

                var sentIds = await db.Messages.AsNoTracking().Where(m => chunk.Contains(m.Id) && m.MailboxFolder != null && m.MailboxFolder.Name == MailboxFolder.SENT)
                    .Select(m => m.Id).ToListAsync(ct);
                foreach (Guid id in chunk.Where(c => !result.ContainsKey(c)))
                {
                    result[id] = sentIds.Contains(id) ? sent : inbox;
                }
            }

            return result;
        }

        private async Task<List<ExportMessageData>> LoadBatchAsync(Guid[] ids, string[] folderOf, AccessPrincipal principal, List<string> problems, CancellationToken ct, ExportJob job)
        {
            Guid userId = principal.UserId.Value;
            List<Message> messages = await access.ApplyScope(db.Messages.AsNoTracking(), principal).Where(m => ids.Contains(m.Id))
                .Include(m => m.Relays).Include(m => m.Recipients).ToListAsync(ct);
            Dictionary<Guid, UserMessageState> states = (await db.UserMessageStates.AsNoTracking().Where(s => s.UserId == userId && ids.Contains(s.MessageId)).ToListAsync(ct))
                .ToDictionary(s => s.MessageId);
            var result = new List<ExportMessageData>();
            for (int i = 0; i < ids.Length; i++)
            {
                Message message = messages.FirstOrDefault(m => m.Id == ids[i]);
                if (message == null)
                {
                    job.ErrorCount++;
                    AddProblem(problems, "Message " + ids[i] + " is no longer available and was skipped.");
                    continue;
                }

                // ADR-091: every format is made from this content; the entity is not tracked, so nothing is saved.
                message.Data = HiddenRecipientHeaders.ForPrincipal(message.Data, principal);
                states.TryGetValue(message.Id, out UserMessageState state);
                result.Add(new ExportMessageData
                {
                    Message = message,
                    Folder = folderOf[i],
                    IsRead = state?.IsRead ?? !message.IsUnread,
                    IsFlagged = state?.IsImportant ?? false,
                    Categories = state?.Categories,
                });
            }

            return result;
        }

        private static void AddProblem(List<string> problems, string text)
        {
            if (problems.Count < MaxStoredMessages)
            {
                problems.Add(text);
            }
        }

        private async Task ThrowIfCancelledAsync(ExportJob job, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ExportJobStatus status = await db.ExportJobs.AsNoTracking().Where(j => j.Id == job.Id).Select(j => j.Status).SingleAsync(ct);
            if (status == ExportJobStatus.Cancelled)
            {
                throw new OperationCanceledException();
            }
        }

        private async Task ReportAsync(ExportJob job, int processed, CancellationToken ct)
        {
            job.ProcessedCount = processed;
            await db.Database.ExecuteSqlAsync(
                $"UPDATE ExportJobs SET ProcessedCount = {processed}, ErrorCount = {job.ErrorCount}, TotalCount = {job.TotalCount} WHERE Id = {job.Id.ToString().ToUpperInvariant()}", ct);
        }

        private async Task WriteTabularAsync(ExportJob job, ExportFormats format, ExportColumnsAndOptions settings, List<Item> items, AccessPrincipal principal,
            Stream output, List<string> problems, CancellationToken ct)
        {
            using ITabularWriter writer = format == ExportFormats.Csv
                ? new CsvTabularWriter(output, settings.Columns, settings.Tabular)
                : new XlsxTabularWriter(output, settings.Columns, settings.Tabular);
            int processed = 0;
            foreach (Item[] chunk in Chunks(items.ToArray(), BatchSize))
            {
                await ThrowIfCancelledAsync(job, ct);
                List<ExportMessageData> batch = await LoadBatchAsync(chunk.Select(c => c.Id).ToArray(), chunk.Select(c => c.Folder).ToArray(), principal, problems, ct, job);
                foreach (ExportMessageData data in batch)
                {
                    try
                    {
                        writer.AddRow(data.Folder, ExportRowBuilder.Build(settings.Columns, data, principal));
                        processed++;
                    }
                    catch (Exception e) when (e is InvalidOperationException || e is IOException || e is FormatException)
                    {
                        job.ErrorCount++;
                        AddProblem(problems, "Message " + data.Message.Id + " could not be converted (" + e.GetType().Name + ").");
                    }
                }

                await ReportAsync(job, processed + job.ErrorCount, ct);
            }

            writer.Finish();
            if (writer.TruncatedCells > 0)
            {
                AddProblem(problems, writer.TruncatedCells + " cell(s) longer than the Excel limit of 32,767 characters were truncated.");
            }

            job.ProcessedCount = processed;
        }

        public const int MaxCombinedPdfMessages = 2000;

        /// <summary>Writes the PST export; returns true when it had to be split into several files delivered as a ZIP.</summary>
        private async Task<bool> WritePstAsync(ExportJob job, ExportJobRequest request, List<Item> items, AccessPrincipal principal, Stream output,
            List<string> problems, CancellationToken ct)
        {
            long maxBytes = 2000L * 1024 * 1024;
            if (request.Options != null && request.Options.TryGetValue("pstMaxSizeMb", out string configured)
                && long.TryParse(configured, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long mb))
            {
                maxBytes = Math.Max(50, Math.Min(40000, mb)) * 1024 * 1024;
            }

            string[] folderPaths = items.Select(i => i.Folder).Where(f => !string.IsNullOrEmpty(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            int parts = 0;
            Pst.PstBuilder builder = null;
            Pst.PstBuilder Open()
            {
                parts++;
                return new Pst.PstBuilder(store.CreateTemp(job.Id, parts), "Exported messages", folderPaths);
            }

            try
            {
                builder = Open();
                int processed = 0;
                foreach (Item[] chunk in Chunks(items.ToArray(), 25))
                {
                    await ThrowIfCancelledAsync(job, ct);
                    List<ExportMessageData> batch = await LoadBatchAsync(chunk.Select(c => c.Id).ToArray(), chunk.Select(c => c.Folder).ToArray(), principal, problems, ct, job);
                    foreach (ExportMessageData data in batch)
                    {
                        try
                        {
                            if (builder.Position > maxBytes && builder.MessageCount > 0)
                            {
                                builder.Finish();
                                builder = Open();
                            }

                            builder.AddMessage(data.Folder, PstMessageMapper.Map(data, principal, text => AddProblem(problems, text)));
                            processed++;
                        }
                        catch (Exception e) when (e is InvalidOperationException || e is IOException || e is FormatException || e is ArgumentException || e is OverflowException)
                        {
                            job.ErrorCount++;
                            AddProblem(problems, "Message " + data.Message.Id + " could not be converted (" + e.GetType().Name + ").");
                        }
                    }

                    await ReportAsync(job, processed + job.ErrorCount, ct);
                }

                builder.Finish();
                builder = null;
                job.ProcessedCount = processed;
                if (parts == 1)
                {
                    using FileStream source = new FileStream(store.TempPath(job.Id, 1), FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
                    await source.CopyToAsync(output, ct);
                    return false;
                }

                AddProblem(problems, "The export was split into " + parts + " PST files (each about " + maxBytes / 1024 / 1024 + " MB at most).");
                using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
                for (int part = 1; part <= parts; part++)
                {
                    ZipArchiveEntry entry = zip.CreateEntry("export-part" + part + ".pst", CompressionLevel.Fastest);
                    using Stream target = entry.Open();
                    using FileStream source = new FileStream(store.TempPath(job.Id, part), FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
                    await source.CopyToAsync(target, ct);
                }

                return true;
            }
            finally
            {
                builder?.Dispose();
                for (int part = 1; part <= parts; part++)
                {
                    store.DeleteTemp(job.Id, part);
                }
            }
        }

        /// <summary>Writes the PDF export; returns true when the result is a ZIP of one PDF per message.</summary>
        private async Task<bool> WritePdfAsync(ExportJob job, ExportJobRequest request, List<Item> items, AccessPrincipal principal, Stream output,
            List<string> problems, CancellationToken ct)
        {
            PdfExportOptions pdf = PdfExportOptions.From(request.Options);
            DateTime exportedAt = UtcNow;
            int processed = 0;
            if (pdf.Combined)
            {
                if (items.Count > MaxCombinedPdfMessages)
                {
                    throw new ExportAbortException("A single combined PDF is limited to " + MaxCombinedPdfMessages + " messages (this export has " + items.Count
                        + "). Choose one PDF per message (ZIP) or narrow the scope.");
                }

                var document = new Pdf.PdfDocument(ToDocumentOptions(pdf, exportedAt, items.Count, true));
                foreach (Item[] chunk in Chunks(items.ToArray(), BatchSize))
                {
                    await ThrowIfCancelledAsync(job, ct);
                    List<ExportMessageData> batch = await LoadBatchAsync(chunk.Select(c => c.Id).ToArray(), chunk.Select(c => c.Folder).ToArray(), principal, problems, ct, job);
                    foreach (ExportMessageData data in batch)
                    {
                        try
                        {
                            PdfMessageRenderer.Render(document, data, principal, pdf, exportedAt);
                            processed++;
                        }
                        catch (Exception e) when (e is InvalidOperationException || e is IOException || e is FormatException || e is ArgumentException)
                        {
                            job.ErrorCount++;
                            AddProblem(problems, "Message " + data.Message.Id + " could not be converted (" + e.GetType().Name + ").");
                        }
                    }

                    await ReportAsync(job, processed + job.ErrorCount, ct);
                }

                if (document.SectionCount == 0)
                {
                    document.Paragraph("No messages in this export.");
                }

                document.Save(output);
                job.ProcessedCount = processed;
                return false;
            }

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
            foreach (Item[] chunk in Chunks(items.ToArray(), 25))
            {
                await ThrowIfCancelledAsync(job, ct);
                List<ExportMessageData> batch = await LoadBatchAsync(chunk.Select(c => c.Id).ToArray(), chunk.Select(c => c.Folder).ToArray(), principal, problems, ct, job);
                foreach (ExportMessageData data in batch)
                {
                    try
                    {
                        var document = new Pdf.PdfDocument(ToDocumentOptions(pdf, exportedAt, 1, false));
                        PdfMessageRenderer.Render(document, data, principal, pdf, exportedAt);
                        string directory = ArchivePath.Directory(data.Folder);
                        string fileName = PdfMessageRenderer.EntryName(data.Message.Subject, data.Message.ReceivedDate);
                        string entryName = directory + fileName;
                        for (int n = 2; !names.Add(entryName); n++)
                        {
                            entryName = directory + Path.GetFileNameWithoutExtension(fileName) + " (" + n + ").pdf";
                        }

                        ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.NoCompression);
                        using Stream s = entry.Open();
                        document.Save(s);
                        processed++;
                    }
                    catch (Exception e) when (e is InvalidOperationException || e is IOException || e is FormatException || e is ArgumentException)
                    {
                        job.ErrorCount++;
                        AddProblem(problems, "Message " + data.Message.Id + " could not be converted (" + e.GetType().Name + ").");
                    }
                }

                await ReportAsync(job, processed + job.ErrorCount, ct);
            }

            job.ProcessedCount = processed;
            return true;
        }

        private static Pdf.PdfDocumentOptions ToDocumentOptions(PdfExportOptions pdf, DateTime exportedAt, int count, bool combined)
        {
            Pdf.PdfDocumentOptions document = pdf.ToDocument("Exported messages", exportedAt, combined);
            if (document.TitlePage)
            {
                document.TitleLines.Add(count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " message(s)");
                if (pdf.ExportDate)
                {
                    document.TitleLines.Add("Exported " + exportedAt.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " UTC");
                }
            }

            return document;
        }

        private async Task WriteArchiveAsync(ExportJob job, ExportFormats format, List<Item> items, AccessPrincipal principal, Stream output,
            List<string> problems, CancellationToken ct)
        {
            string kind = format == ExportFormats.Eml ? "eml" : "msg";
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int processed = 0;
            using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
            foreach (Item[] chunk in Chunks(items.ToArray(), 25))
            {
                await ThrowIfCancelledAsync(job, ct);
                foreach (Item item in chunk)
                {
                    ExportResult result = await messageExport.PrepareAsync(principal, new[] { item.Id }, kind, ct);
                    if (result.Outcome != Transfer.ExportOutcome.Succeeded || result.Files.Count == 0)
                    {
                        job.ErrorCount++;
                        AddProblem(problems, "Message " + item.Id + " could not be exported (" + result.Outcome + ").");
                        continue;
                    }

                    foreach (ExportedFile file in result.Files)
                    {
                        string directory = ArchivePath.Directory(item.Folder);
                        string entryName = directory + file.Name;
                        for (int n = 2; !names.Add(entryName); n++)
                        {
                            entryName = directory + Path.GetFileNameWithoutExtension(file.Name) + " (" + n + ")" + Path.GetExtension(file.Name);
                        }

                        ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                        using Stream s = entry.Open();
                        await s.WriteAsync(file.Content, ct);
                    }

                    processed++;
                }

                await ReportAsync(job, processed + job.ErrorCount, ct);
            }

            job.ProcessedCount = processed;
        }
    }
}
