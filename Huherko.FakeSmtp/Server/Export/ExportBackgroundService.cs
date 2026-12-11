using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.Server.Export
{
    /// <summary>
    /// ADR-064: wykonuje zadania eksportu w tle (kolejka, ograniczona liczba równoległych zadań), po starcie przywraca
    /// kolejkę i oznacza przerwane zadania jako nieudane oraz okresowo usuwa wygasłe i osierocone pliki.
    /// </summary>
    public sealed class ExportBackgroundService : BackgroundService
    {
        private readonly ExportQueue queue;
        private readonly IServiceScopeFactory scopes;
        private readonly IOptionsMonitor<ServerOptions> options;
        private readonly ExportFileStore store;
        private readonly ILogger<ExportBackgroundService> logger;

        public ExportBackgroundService(ExportQueue queue, IServiceScopeFactory scopes, IOptionsMonitor<ServerOptions> options, ExportFileStore store,
            ILogger<ExportBackgroundService> logger)
        {
            this.queue = queue;
            this.scopes = scopes;
            this.options = options;
            this.store = store;
            this.logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                await RecoverAsync(stoppingToken);
                _ = Task.Run(() => CleanupLoopAsync(stoppingToken), stoppingToken);
                var running = new List<Task>();
                var gate = new SemaphoreSlim(Math.Max(1, options.CurrentValue.ExportMaxConcurrentJobs));
                await foreach (Guid jobId in queue.Reader.ReadAllAsync(stoppingToken))
                {
                    await gate.WaitAsync(stoppingToken);
                    running.RemoveAll(t => t.IsCompleted);
                    running.Add(Task.Run(async () =>
                    {
                        try
                        {
                            await RunOneAsync(jobId, stoppingToken);
                        }
                        finally
                        {
                            gate.Release();
                        }
                    }, stoppingToken));
                }
            }
            catch (OperationCanceledException)
            {
                // zatrzymanie serwera
            }
        }

        private async Task RunOneAsync(Guid jobId, CancellationToken stoppingToken)
        {
            CancellationTokenSource source = queue.Register(jobId, stoppingToken);
            try
            {
                using IServiceScope scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<ExportRunner>().RunAsync(jobId, source.Token);
            }
            catch (OperationCanceledException)
            {
                // anulowanie albo zatrzymanie serwera; stan zapisuje runner
            }
            catch (Exception e) when (e is InvalidOperationException || e is DbUpdateException || e is IOException)
            {
                logger.LogError("Export job {JobId} crashed ({Error})", jobId, e.GetType().Name);
            }
            finally
            {
                queue.Unregister(jobId);
                source.Dispose();
            }
        }

        private async Task RecoverAsync(CancellationToken ct)
        {
            using IServiceScope scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FakeSmtpDbContext>();
            foreach (ExportJob job in await db.ExportJobs.Where(j => j.Status == ExportJobStatus.Running).ToListAsync(ct))
            {
                job.Status = ExportJobStatus.Failed;
                job.FinishedAt = DateTime.UtcNow;
                job.MessagesJson = "[\"The server was restarted while the export was running.\"]";
                store.DiscardPart(job.Id);
            }

            await db.SaveChangesAsync(ct);
            foreach (Guid id in await db.ExportJobs.AsNoTracking().Where(j => j.Status == ExportJobStatus.Queued).OrderBy(j => j.CreatedAt).Select(j => j.Id).ToListAsync(ct))
            {
                queue.Enqueue(id);
            }
        }

        private async Task CleanupLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using IServiceScope scope = scopes.CreateScope();
                    await CleanupAsync(scope.ServiceProvider.GetRequiredService<FakeSmtpDbContext>(), store, DateTime.UtcNow, ct);
                    await Task.Delay(TimeSpan.FromMinutes(10), ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception e) when (e is InvalidOperationException || e is DbUpdateException || e is IOException)
                {
                    logger.LogWarning("Export cleanup failed ({Error})", e.GetType().Name);
                    await Task.Delay(TimeSpan.FromMinutes(1), ct);
                }
            }
        }

        /// <summary>Usuwa pliki wygasłych zadań, stare wiersze zadań (7 dni po zakończeniu) i pliki, do których nie ma zadania.</summary>
        public static async Task CleanupAsync(FakeSmtpDbContext db, ExportFileStore store, DateTime now, CancellationToken ct)
        {
            foreach (ExportJob job in await db.ExportJobs.Where(j => j.Status == ExportJobStatus.Completed && j.ExpiresAt != null && j.ExpiresAt < now).ToListAsync(ct))
            {
                store.Delete(job.StoredFile);
                job.StoredFile = null;
                job.Status = ExportJobStatus.Expired;
            }

            DateTime old = now.AddDays(-7);
            foreach (ExportJob job in await db.ExportJobs.Where(j => j.FinishedAt != null && j.FinishedAt < old && j.Status != ExportJobStatus.Queued && j.Status != ExportJobStatus.Running).ToListAsync(ct))
            {
                store.Delete(job.StoredFile);
                db.ExportJobs.Remove(job);
            }

            await db.SaveChangesAsync(ct);

            var referenced = new HashSet<string>(await db.ExportJobs.AsNoTracking().Where(j => j.StoredFile != null).Select(j => j.StoredFile).ToListAsync(ct), StringComparer.OrdinalIgnoreCase);
            var activePart = new HashSet<string>(
                (await db.ExportJobs.AsNoTracking().Where(j => j.Status == ExportJobStatus.Running || j.Status == ExportJobStatus.Queued).Select(j => j.Id).ToListAsync(ct))
                .Select(id => ExportFileStore.StoredName(id) + ".part"), StringComparer.OrdinalIgnoreCase);
            foreach (string name in store.ListNames())
            {
                if (referenced.Contains(name) || activePart.Contains(name))
                {
                    continue;
                }

                string path = store.PathOf(name);
                if (File.Exists(path) && File.GetLastWriteTimeUtc(path) < now.AddHours(-1))
                {
                    store.Delete(name);
                }
            }
        }
    }
}
