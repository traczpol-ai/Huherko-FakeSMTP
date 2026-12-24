using System;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace Huherko.FakeSmtp.Server.Html
{
    /// <summary>
    /// The start page of Swagger UI (<c>/api/index.html</c>). The page built into NSwag starts the UI with an inline script, which the
    /// Content-Security-Policy of the panel blocks, so the page stayed empty. This one loads the same files of NSwag and starts them with
    /// <c>api-docs.js</c>. It runs behind the authorization, like the rest of Swagger UI.
    /// </summary>
    public static class ApiDocumentationPage
    {
        public const string Path = "/api/index.html";

        public static string Html(string title) =>
            "<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n<script src=\"../csp-report.js\"></script>\n<title>" + WebUtility.HtmlEncode(title) + "</title>\n" +
            "<link rel=\"stylesheet\" href=\"./swagger-ui.css\">\n<link rel=\"stylesheet\" href=\"./index.css\">\n" +
            "<link rel=\"icon\" type=\"image/svg+xml\" href=\"../favicon.svg\">\n</head>\n<body>\n<div id=\"swagger-ui\"></div>\n" +
            "<script src=\"./swagger-ui-bundle.js\"></script>\n<script src=\"../api-docs.js\"></script>\n</body>\n</html>\n";

        public static Task InvokeAsync(HttpContext context, Func<Task> next, string title)
        {
            bool isPage = string.Equals(context.Request.Path.Value, Path, StringComparison.OrdinalIgnoreCase);
            if (!isPage || !(HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)))
            {
                return next();
            }

            context.Response.ContentType = "text/html; charset=utf-8";
            return HttpMethods.IsHead(context.Request.Method) ? Task.CompletedTask : context.Response.WriteAsync(Html(title));
        }
    }
}
