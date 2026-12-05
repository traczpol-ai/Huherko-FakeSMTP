using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>Sesje Web po stronie serwera (O8, ADR-038).</summary>
    public interface IWebSessionService
    {
        /// <summary>Tworzy sesję dla zalogowanego użytkownika i zwraca jej identyfikator (claim <c>fakesmtp:sid</c>).</summary>
        Task<Guid> CreateAsync(Guid userId, string clientAddress, CancellationToken cancellationToken = default);

        /// <summary>Czy sesja istnieje, należy do użytkownika, nie jest unieważniona ani wygasła; odświeża <c>LastSeenAt</c>.</summary>
        Task<bool> ValidateAsync(Guid sessionId, Guid userId, CancellationToken cancellationToken = default);

        /// <summary>Unieważnia sesję (wylogowanie). Zwraca <c>false</c>, gdy jej nie było.</summary>
        Task<bool> RevokeAsync(Guid sessionId, CancellationToken cancellationToken = default);

        /// <summary>Unieważnia wszystkie sesje użytkownika (np. odzyskanie dostępu administratora).</summary>
        Task<int> RevokeAllAsync(Guid userId, CancellationToken cancellationToken = default);
    }

    public class WebSessionService : IWebSessionService
    {
        /// <summary>Jak <c>ExpireTimeSpan</c> cookie (przesuwane): po tylu godzinach bezczynności sesja wygasa.</summary>
        public static readonly TimeSpan IdleTimeout = TimeSpan.FromHours(8);

        /// <summary>Jak często najwyżej zapisujemy <c>LastSeenAt</c> (zamiast zapisu przy każdym żądaniu).</summary>
        public static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(1);

        private readonly FakeSmtpDbContext dbContext;
        private readonly TimeProvider clock;

        public WebSessionService(FakeSmtpDbContext dbContext, TimeProvider clock = null)
        {
            this.dbContext = dbContext;
            this.clock = clock ?? TimeProvider.System;
        }

        private DateTime UtcNow => clock.GetUtcNow().UtcDateTime;

        public async Task<Guid> CreateAsync(Guid userId, string clientAddress, CancellationToken cancellationToken = default)
        {
            DateTime now = UtcNow;
            await PruneAsync(now, cancellationToken);
            var session = new WebSession
            {
                UserId = userId,
                CreatedAt = now,
                LastSeenAt = now,
                ClientAddress = clientAddress?.Length > 45 ? clientAddress.Substring(0, 45) : clientAddress,
            };
            dbContext.WebSessions.Add(session);
            await dbContext.SaveChangesAsync(cancellationToken);
            return session.Id;
        }

        public async Task<bool> ValidateAsync(Guid sessionId, Guid userId, CancellationToken cancellationToken = default)
        {
            DateTime now = UtcNow;
            WebSession session = await dbContext.WebSessions.SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken);
            if (session == null || session.UserId != userId || session.RevokedAt != null || now - session.LastSeenAt > IdleTimeout)
            {
                return false;
            }

            if (now - session.LastSeenAt >= TouchInterval)
            {
                session.LastSeenAt = now;
                await dbContext.SaveChangesAsync(cancellationToken);
            }

            return true;
        }

        public async Task<bool> RevokeAsync(Guid sessionId, CancellationToken cancellationToken = default)
        {
            WebSession session = await dbContext.WebSessions.SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken);
            if (session == null || session.RevokedAt != null)
            {
                return false;
            }

            session.RevokedAt = UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }

        public async Task<int> RevokeAllAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            DateTime now = UtcNow;
            var sessions = await dbContext.WebSessions.Where(s => s.UserId == userId && s.RevokedAt == null).ToListAsync(cancellationToken);
            foreach (var session in sessions)
            {
                session.RevokedAt = now;
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            return sessions.Count;
        }

        /// <summary>Usuwa sesje unieważnione albo wygasłe (przy tworzeniu nowej sesji, bez osobnego zadania w tle).</summary>
        private async Task PruneAsync(DateTime now, CancellationToken cancellationToken)
        {
            DateTime idleLimit = now - IdleTimeout;
            var stale = await dbContext.WebSessions
                .Where(s => s.RevokedAt != null || s.LastSeenAt < idleLimit)
                .ToListAsync(cancellationToken);
            if (stale.Count > 0)
            {
                dbContext.WebSessions.RemoveRange(stale);
            }
        }
    }
}
