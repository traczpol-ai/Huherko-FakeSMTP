using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace Huherko.FakeSmtp.Server.Html
{
    /// <summary>
    /// Security audit (2026-12): baseline response headers for every response and a generic 500 body for unhandled exceptions.
    /// Before, <c>UseDeveloperExceptionPage()</c> ran in every environment and an unhandled exception returned a page with a stack
    /// trace, source paths, request headers and cookies (CWE-209 / CWE-200).
    /// </summary>
    public static class BaselineResponsePolicy
    {
        /// <summary>
        /// The panel must not be framed by other origins (clickjacking). The message preview iframe is same-origin,
        /// so SAMEORIGIN (not DENY) keeps it working. Set before the pipeline runs; content endpoints may override later.
        /// </summary>
        public static void ApplyBaselineHeaders(HttpResponse response)
        {
            if (response == null)
            {
                return;
            }

            response.Headers["X-Frame-Options"] = "SAMEORIGIN";
            response.Headers["Referrer-Policy"] = "no-referrer";
            response.Headers["X-Permitted-Cross-Domain-Policies"] = "none";
            response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
        }

        /// <summary>
        /// Keeps windows and pages of other origins away from the panel. The opener policy only counts on HTTPS and on the local computer;
        /// on other plain HTTP addresses browsers ignore it and write an error to the console, so it is not sent there.
        /// </summary>
        public static void ApplyCrossOriginHeaders(HttpContext context)
        {
            if (context == null)
            {
                return;
            }

            string host = context.Request.Host.Host;
            bool loopback = string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
                || (System.Net.IPAddress.TryParse(host?.Trim('[', ']'), out var address) && System.Net.IPAddress.IsLoopback(address));
            if (context.Request.IsHttps || loopback)
            {
                context.Response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
            }

            context.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        }

        /// <summary>
        /// HSTS (SA-005): only on HTTPS requests (a browser ignores it on HTTP anyway), no includeSubDomains and no preload,
        /// so a local or intranet host name cannot lock other sites out. <paramref name="maxAgeSeconds"/> 0 = off.
        /// </summary>
        public static void ApplyHsts(HttpContext context, int maxAgeSeconds)
        {
            if (context != null && maxAgeSeconds > 0 && context.Request.IsHttps)
            {
                context.Response.Headers["Strict-Transport-Security"] = "max-age=" + maxAgeSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        public const string BadRequestBody = "{\"title\":\"The request could not be read.\",\"status\":400}";

        public const string GenericErrorBody = "{\"title\":\"An unexpected error occurred.\",\"status\":500}";

        /// <summary>
        /// Round 4 (R4-002): a form field name with unbalanced brackets (for example "[") makes ASP.NET's form value provider throw an
        /// ArgumentException while binding. That is the client's malformed request, not a server fault: it is answered with 400 without
        /// details and is not logged as an error of the server.
        /// </summary>
        public static bool IsMalformedFormKey(Exception exception) =>
            exception is ArgumentException && exception.Message.Contains("invalid JQuery syntax", StringComparison.Ordinal);

        /// <summary>Writes a 500 with no exception details (the exception is logged by the host).</summary>
        public static Task WriteGenericErrorAsync(HttpContext context)
        {
            bool badFormKey = IsMalformedFormKey(context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error);
            context.Response.Clear();
            context.Response.StatusCode = badFormKey ? StatusCodes.Status400BadRequest : StatusCodes.Status500InternalServerError;
            context.Response.ContentType = "application/problem+json";
            context.Response.Headers.CacheControl = "no-store";
            return context.Response.WriteAsync(badFormKey ? BadRequestBody : GenericErrorBody);
        }
    }
}
