using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Identity;

namespace Huherko.FakeSmtp.Hubs
{
    /// <summary>
    /// R5-001: SignalR sprawdza uwierzytelnienie tylko przy podłączeniu. Otwarte połączenie przeżywało wylogowanie, unieważnienie sesji,
    /// zmianę hasła (nowy SecurityStamp), wyłączenie konta, zdjęcie roli Administrator i unieważnienie tokenu API, a członek grupy
    /// administratorów dalej dostawał log serwera i zdarzenia sesji SMTP. Ta usługa co kilkadziesiąt sekund sprawdza każde połączenie
    /// tak samo jak żądanie HTTP (konto aktywne, ten sam stamp i ta sama rola, sesja serwera ważna, token nieunieważniony)
    /// i przerywa te, które już nie przejdą; klient łączy się wtedy ponownie z aktualnymi claimami albo dostaje 401.
    /// Nie odnawia sesji (nie zapisuje LastSeenAt), więc otwarta karta nie wydłuża bezczynności.
    /// </summary>
    public sealed class HubConnectionRevalidator : BackgroundService
    {
        public static readonly TimeSpan Interval = TimeSpan.FromSeconds(20);

        private readonly ConnectedUsersRegistry registry;
        private readonly IServiceScopeFactory scopes;
        private readonly ILogger<HubConnectionRevalidator> logger;
        private readonly TimeProvider clock;

        public HubConnectionRevalidator(ConnectedUsersRegistry registry, IServiceScopeFactory scopes,
            ILogger<HubConnectionRevalidator> logger, TimeProvider clock = null)
        {
            this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
            this.scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
            this.clock = clock ?? TimeProvider.System;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(Interval);
            try
            {
                while (await timer.WaitForNextTickAsync(stoppingToken))
                {
                    try
                    {
                        int closed = await RevalidateOnceAsync(stoppingToken);
                        if (closed > 0)
                        {
                            logger.LogInformation("Closed {Count} SignalR connection(s) whose sign-in is no longer valid.", closed);
                        }
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception e)
                    {
                        logger.LogWarning(e, "Re-validating SignalR connections failed; will retry.");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // zatrzymanie hosta
            }
        }

        /// <summary>Jedno sprawdzenie wszystkich śledzonych połączeń; zwraca liczbę przerwanych.</summary>
        public async Task<int> RevalidateOnceAsync(CancellationToken cancellationToken)
        {
            IReadOnlyList<KeyValuePair<string, HubCallerContext>> tracked = registry.GetTrackedConnections();
            if (tracked.Count == 0)
            {
                return 0;
            }

            using IServiceScope scope = scopes.CreateScope();
            var accounts = scope.ServiceProvider.GetRequiredService<IAccountService>();
            var db = scope.ServiceProvider.GetRequiredService<FakeSmtpDbContext>();
            DateTime now = clock.GetUtcNow().UtcDateTime;
            int closed = 0;

            foreach (KeyValuePair<string, HubCallerContext> connection in tracked)
            {
                bool valid;
                try
                {
                    valid = await IsStillValidAsync(connection.Value.User, accounts, db, now, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception e)
                {
                    // Błąd bazy nie jest powodem do rozłączania wszystkich; spróbujemy ponownie.
                    logger.LogDebug(e, "Could not re-validate a SignalR connection.");
                    continue;
                }

                if (!valid)
                {
                    connection.Value.Abort();
                    registry.Remove(connection.Key);
                    closed++;
                }
            }

            return closed;
        }

        private static async Task<bool> IsStillValidAsync(ClaimsPrincipal principal, IAccountService accounts, FakeSmtpDbContext db,
            DateTime now, CancellationToken cancellationToken)
        {
            Guid? userId = AppAuth.GetUserId(principal);
            if (!userId.HasValue)
            {
                return false;
            }

            string claimedRole = principal.FindFirstValue(ClaimTypes.Role);
            string tokenClaim = principal.FindFirstValue(AppAuth.TokenIdClaim);

            if (!string.IsNullOrEmpty(tokenClaim))
            {
                // Połączenie uwierzytelnione tokenem API: token musi istnieć, nie być unieważniony ani wygasły, a właściciel aktywny.
                if (!Guid.TryParseExact(tokenClaim, "N", out Guid tokenId))
                {
                    return false;
                }

                ApiToken token = await db.ApiTokens.AsNoTracking().Include(t => t.User).ThenInclude(u => u.Role)
                    .SingleOrDefaultAsync(t => t.Id == tokenId, cancellationToken);
                if (token == null || token.UserId != userId.Value || token.RevokedAt != null
                    || (token.ExpiresAt.HasValue && token.ExpiresAt.Value <= now)
                    || token.User == null || !token.User.IsEnabled || string.IsNullOrEmpty(token.User.PasswordHash))
                {
                    return false;
                }

                return string.Equals(RoleOf(token.User), claimedRole, StringComparison.Ordinal);
            }

            string stamp = principal.FindFirstValue(AppAuth.SecurityStampClaim);
            AppUser user = await accounts.FindActiveUserAsync(userId.Value, stamp, cancellationToken);
            if (user == null || !string.Equals(RoleOf(user), claimedRole, StringComparison.Ordinal))
            {
                return false;
            }

            Guid? sessionId = AppAuth.GetSessionId(principal);
            if (!sessionId.HasValue)
            {
                return false;
            }

            WebSession session = await db.WebSessions.AsNoTracking().SingleOrDefaultAsync(s => s.Id == sessionId.Value, cancellationToken);
            return session != null && session.UserId == user.Id && session.RevokedAt == null
                && now - session.LastSeenAt <= WebSessionService.IdleTimeout;
        }

        private static string RoleOf(AppUser user) =>
            AppAuth.CreatePrincipal(user).FindFirstValue(ClaimTypes.Role);
    }
}
