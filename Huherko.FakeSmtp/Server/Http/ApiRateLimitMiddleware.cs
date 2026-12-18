using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.Server.Http
{
    /// <summary>
    /// S8-005: per request limit for <c>/api/*</c>. Signed-in callers are counted per account (<c>ApiRateLimitPerMinute</c>, default 1200),
    /// callers without an identity (sign-in, setup, probes) per client address (<c>ApiAnonymousRateLimitPerMinute</c>, default 600).
    /// 0 switches a limit off. Over the limit the answer is HTTP 429 with <c>Retry-After</c>. Static files and the SignalR hub are not counted.
    /// Runs after authentication, so the key is the verified account and a forged cookie only costs its sender's own address budget.
    /// </summary>
    public sealed class ApiRateLimitMiddleware
    {
        private readonly RequestDelegate next;
        private readonly IOptionsMonitor<ServerOptions> options;
        private readonly ApiRateLimiter limiter;

        public ApiRateLimitMiddleware(RequestDelegate next, IOptionsMonitor<ServerOptions> options, ApiRateLimiter limiter)
        {
            this.next = next;
            this.options = options;
            this.limiter = limiter;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            if (!context.Request.Path.StartsWithSegments("/api"))
            {
                await next(context);
                return;
            }

            ServerOptions current = options.CurrentValue;
            string account = context.User?.Identity?.IsAuthenticated == true ? context.User.FindFirstValue(ClaimTypes.NameIdentifier) : null;
            bool allowed;
            int retry;
            if (account != null)
            {
                allowed = limiter.TryAcquire("u:" + account, current.ApiRateLimitPerMinute, out retry);
            }
            else
            {
                allowed = limiter.TryAcquire("ip:" + context.Connection.RemoteIpAddress, current.ApiAnonymousRateLimitPerMinute, out retry);
            }

            if (allowed)
            {
                await next(context);
                return;
            }

            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            context.Response.Headers.RetryAfter = retry.ToString(System.Globalization.CultureInfo.InvariantCulture);
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("{\"title\":\"Too many requests.\",\"status\":429,\"retryAfterSeconds\":" + retry + "}");
        }
    }
}
