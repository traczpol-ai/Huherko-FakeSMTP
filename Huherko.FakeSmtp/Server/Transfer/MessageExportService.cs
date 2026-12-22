using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.Server.Acl;

namespace Huherko.FakeSmtp.Server.Transfer
{
    public enum ExportOutcome
    {
        Succeeded,
        NotFound,
        TooLarge,
        ConversionFailed,
    }

    public sealed class ExportedFile
    {
        public Guid Id { get; init; }
        public string Subject { get; init; }
        public string Name { get; init; }
        public byte[] Content { get; init; }
    }

    public sealed class ExportResult
    {
        public ExportOutcome Outcome { get; init; }
        public IReadOnlyList<ExportedFile> Files { get; init; } = Array.Empty<ExportedFile>();
    }

    /// <summary>
    /// ADR-061: przygotowuje pliki .eml albo .msg wyłącznie z wiadomości w zakresie wywołującego (ACL, grupy, jawne dostępy,
    /// indywidualne usunięcia). Wiadomości spoza zakresu są pomijane tak samo jak nieistniejące.
    /// </summary>
    public interface IMessageExportService
    {
        Task<ExportResult> PrepareAsync(AccessPrincipal principal, IReadOnlyCollection<Guid> ids, string format, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc />
    public sealed class MessageExportService : IMessageExportService
    {
        public const long MaxBytes = 100L * 1024 * 1024;

        private readonly FakeSmtpDbContext dbContext;
        private readonly IMessageAccessService accessService;

        public MessageExportService(FakeSmtpDbContext dbContext, IMessageAccessService accessService)
        {
            this.dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
            this.accessService = accessService ?? throw new ArgumentNullException(nameof(accessService));
        }

        public async Task<ExportResult> PrepareAsync(AccessPrincipal principal, IReadOnlyCollection<Guid> ids, string format, CancellationToken cancellationToken = default)
        {
            if (principal?.UserId == null || ids == null || ids.Count == 0)
            {
                return new ExportResult { Outcome = ExportOutcome.NotFound };
            }

            Guid[] wanted = ids.Distinct().ToArray();
            var sizes = await accessService.ApplyScope(dbContext.Messages.AsNoTracking(), principal)
                .Where(m => wanted.Contains(m.Id)).Select(m => new { m.Id, Length = m.Data == null ? 0 : m.Data.Length }).ToListAsync(cancellationToken);
            if (sizes.Count == 0)
            {
                return new ExportResult { Outcome = ExportOutcome.NotFound };
            }

            if (sizes.Sum(s => (long)s.Length) > MaxBytes)
            {
                return new ExportResult { Outcome = ExportOutcome.TooLarge };
            }

            var rows = await accessService.ApplyScope(dbContext.Messages.AsNoTracking(), principal)
                .Where(m => wanted.Contains(m.Id)).Select(m => new { m.Id, m.Subject, m.Data }).ToListAsync(cancellationToken);

            var files = new List<ExportedFile>();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows.Where(r => r.Data != null))
            {
                byte[] data = HiddenRecipientHeaders.ForPrincipal(row.Data, principal); // ADR-091
                byte[] content = data;
                if (format == "msg")
                {
                    try
                    {
                        using var stream = new MemoryStream(data, writable: false);
                        content = MsgConverter.FromMime(await MimeMessage.LoadAsync(stream, cancellationToken));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        return new ExportResult { Outcome = ExportOutcome.ConversionFailed };
                    }
                }

                string stem = MsgConverter.SafeFileName(row.Subject);
                string name = $"{stem}.{format}";
                for (int i = 2; !used.Add(name); i++)
                {
                    name = $"{stem} ({i}).{format}";
                }

                files.Add(new ExportedFile { Id = row.Id, Subject = row.Subject, Name = name, Content = content });
            }

            return new ExportResult { Outcome = files.Count == 0 ? ExportOutcome.NotFound : ExportOutcome.Succeeded, Files = files };
        }
    }
}
