using System;
using Microsoft.AspNetCore.Http;

namespace Huherko.FakeSmtp.Server.Html
{
    /// <summary>
    /// Content-Security-Policy of <c>preview-frame.html</c>, the empty page that holds the frame with the message. The frame of the message
    /// (srcdoc) inherits the policy of the page that contains it, so this page, and not the panel, allows the inline styles of messages.
    /// No script runs under this policy. It is always enforced, also when the policy of the panel is report-only or off.
    /// </summary>
    public static class PreviewFramePolicy
    {
        public const string PagePath = "/preview-frame.html";

        private const string Common =
            "default-src 'none'; script-src 'none'; frame-src 'self'; object-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'self'; ";

        /// <summary>For a sanitised message: nothing is loaded from other hosts.</summary>
        public const string Sanitised =
            Common + "style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self' data:";

        /// <summary>For a message that an administrator shows without the sanitiser: its remote images, styles and fonts may load.</summary>
        public const string Original =
            Common + "style-src 'self' 'unsafe-inline' https: http:; img-src 'self' data: https: http:; font-src 'self' data: https: http:";

        /// <summary>Sets the policy when the request is for the host page. The page itself is public and contains no message.</summary>
        public static void Apply(HttpContext context)
        {
            if (context.Request.Path.Value?.EndsWith(PagePath, StringComparison.OrdinalIgnoreCase) == true)
            {
                context.Response.Headers["Content-Security-Policy"] = context.Request.Query["remote"] == "1" ? Original : Sanitised;
                context.Response.Headers.Remove("X-Frame-Options"); // frame-ancestors says the same; Firefox warns about a page in a frame that has both
            }
        }
    }
}
