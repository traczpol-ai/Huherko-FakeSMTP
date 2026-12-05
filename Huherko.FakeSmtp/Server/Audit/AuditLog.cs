using System;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Identity;
using Serilog;

namespace Huherko.FakeSmtp.Server.Audit
{
    /// <summary>Zapis zdarzeń audytu (etap 14, ADR-033). Tylko dopisywanie: interfejs nie ma odczytu, zmiany ani usuwania.</summary>
    public interface IAuditLog
    {
        /// <summary>
        /// Zapisuje zdarzenie we własnym DbContext (niezależnie od transakcji wywołującego). Błąd zapisu nie przerywa
        /// operacji, którą audytujemy: trafia do logu Serilog jako błąd z nazwą zdarzenia (bez szczegółów).
        /// </summary>
        Task RecordAsync(AuditEntry entry, CancellationToken cancellationToken = default);
    }

    /// <summary>Atrapa bez zapisu, gdy serwis jest konstruowany bez DI (testy starszych komponentów).</summary>
    public sealed class NullAuditLog : IAuditLog
    {
        public static readonly NullAuditLog Instance = new();

        public Task RecordAsync(AuditEntry entry, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    public sealed class AuditLog : IAuditLog
    {
        private static readonly ILogger log = Log.ForContext<AuditLog>();

        private readonly DbContextOptions<FakeSmtpDbContext> dbOptions;
        private readonly IHttpContextAccessor httpContextAccessor;
        private readonly TimeProvider timeProvider;
        private long failureCount;
        private DateTime? lastFailureAt;

        /// <summary>Liczba nieudanych zapisów od startu procesu (diagnostyka).</summary>
        public long FailureCount => Interlocked.Read(ref failureCount);

        public DateTime? LastFailureAt => lastFailureAt;

        public AuditLog(DbContextOptions<FakeSmtpDbContext> dbOptions, IHttpContextAccessor httpContextAccessor = null,
            TimeProvider timeProvider = null)
        {
            this.dbOptions = dbOptions ?? throw new ArgumentNullException(nameof(dbOptions));
            this.httpContextAccessor = httpContextAccessor;
            this.timeProvider = timeProvider ?? TimeProvider.System;
        }

        public async Task RecordAsync(AuditEntry entry, CancellationToken cancellationToken = default)
        {
            if (entry == null)
            {
                return;
            }

            try
            {
                AuditEvent row = await BuildAsync(entry);
                await using var db = new FakeSmtpDbContext(dbOptions);
                db.AuditEvents.Add(row);
                // Bez tokenu anulowania wywołującego: przerwane żądanie HTTP nie może zgubić wpisu audytu.
                await db.SaveChangesAsync(CancellationToken.None);
            }
            catch (Exception e)
            {
                Interlocked.Increment(ref failureCount);
                lastFailureAt = timeProvider.GetUtcNow().UtcDateTime;
                log.Error(e, "Audit event {AuditAction} ({AuditOutcome}) could not be saved", entry.Action, entry.Outcome);
            }
        }

        private async Task<AuditEvent> BuildAsync(AuditEntry entry)
        {
            HttpContext http = entry.IsSystem ? null : httpContextAccessor?.HttpContext;

            Guid? actorId = entry.ActorUserId;
            string actorName = entry.ActorName;
            if (http != null && !entry.ActorUnknown && actorId == null && actorName == null && http.User?.Identity?.IsAuthenticated == true)
            {
                actorId = AppAuth.GetUserId(http.User);
                actorName = http.User.Identity.Name;
            }

            if (actorId.HasValue && actorName == null)
            {
                if (http?.User?.Identity?.IsAuthenticated == true && AppAuth.GetUserId(http.User) == actorId)
                {
                    actorName = http.User.Identity.Name;
                }
                else
                {
                    await using var db = new FakeSmtpDbContext(dbOptions);
                    actorName = await db.AppUsers.AsNoTracking().Where(u => u.Id == actorId.Value)
                        .Select(u => u.UserName).SingleOrDefaultAsync();
                }
            }

            string channel = entry.Channel ?? (http == null ? AuditChannels.System
                : AppAuth.IsApiToken(http.User) ? AuditChannels.Api
                : AuditChannels.Web);
            string sourceIp = entry.SourceIp ?? (http != null ? FormatIp(http.Connection?.RemoteIpAddress) : null);

            return CreateRow(entry, timeProvider.GetUtcNow().UtcDateTime, actorId, actorName, channel, sourceIp);
        }

        /// <summary>
        /// Wiersz dla zdarzenia procesu wewnętrznego zapisywanego w transakcji wywołującego (retencja audytu: usunięcie
        /// i wpis o nim są atomowe).
        /// </summary>
        public static AuditEvent CreateSystemRow(AuditEntry entry, DateTime utcNow) =>
            CreateRow(entry, utcNow, null, "system", AuditChannels.System, null);

        private static AuditEvent CreateRow(AuditEntry entry, DateTime utcNow, Guid? actorId, string actorName, string channel, string sourceIp)
        {
            return new AuditEvent
            {
                Timestamp = utcNow,
                Category = Cut(AuditActions.CategoryOf(entry.Action), AuditModelConfiguration.CategoryMaxLength),
                Action = Cut(entry.Action, AuditModelConfiguration.ActionMaxLength),
                Outcome = entry.Outcome.ToString(),
                ActorUserId = actorId,
                ActorName = Cut(actorName, AuditModelConfiguration.NameMaxLength),
                Channel = Cut(channel, AuditModelConfiguration.ChannelMaxLength),
                SourceIp = Cut(sourceIp, AuditModelConfiguration.IpMaxLength),
                TargetType = Cut(entry.TargetType, AuditModelConfiguration.TargetTypeMaxLength),
                TargetId = Cut(entry.TargetId, AuditModelConfiguration.TargetIdMaxLength),
                TargetName = Cut(entry.TargetName, AuditModelConfiguration.NameMaxLength),
                DetailsJson = LimitDetails(entry.Details),
            };
        }

        /// <summary>Adres IP w postaci kanonicznej (IPv4-mapped → IPv4), jak przy wiadomościach (ADR-021).</summary>
        public static string FormatIp(IPAddress address) => address == null ? null : AclAddressNormalizer.NormalizeIp(address);

        /// <summary>Adres z punktu końcowego gniazda (IMAP/POP3) bez portu.</summary>
        public static string FormatIp(EndPoint endPoint) => endPoint is IPEndPoint ip ? FormatIp(ip.Address) : null;

        private static string LimitDetails(AuditDetails details)
        {
            string json = details?.ToJson();
            if (json == null || json.Length <= AuditModelConfiguration.DetailsMaxLength)
            {
                return json;
            }

            // Pojedyncze wartości są już przycięte; przekroczenie oznacza bardzo wiele pól. Zapisujemy znacznik zamiast
            // uciętego (niepoprawnego) JSON.
            return System.Text.Json.JsonSerializer.Serialize(new { truncated = true, fields = details.Select(d => d.Key).ToArray() });
        }

        private static string Cut(string value, int max)
        {
            if (value == null)
            {
                return null;
            }

            var cleaned = new string(value.Select(c => char.IsControl(c) ? ' ' : c).ToArray());
            return cleaned.Length <= max ? cleaned : cleaned[..max];
        }
    }
}
