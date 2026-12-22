using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Huherko.FakeSmtp.Controllers
{
    /// <summary>
    /// S11-024: remembers which properties the JSON body contains. After model binding a missing number or switch cannot be told
    /// from 0 or <c>false</c>. The body is read before the model binder and rewound for it.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class SuppliedSettingsFilter : Attribute, IAsyncResourceFilter
    {
        private static readonly object Key = new();

        // Same rules as the model binder, so that a body accepted there is accepted here.
        private static readonly JsonDocumentOptions Json = new() { MaxDepth = 32 };

        public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
        {
            HttpRequest request = context.HttpContext.Request;
            request.EnableBuffering();
            ISet<string> names = null;
            try
            {
                using JsonDocument body = await JsonDocument.ParseAsync(request.Body, Json, context.HttpContext.RequestAborted);
                if (body.RootElement.ValueKind == JsonValueKind.Object)
                {
                    names = body.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                }
            }
            catch (JsonException)
            {
                // The model binder refuses it with its own message; TryGetSupplied refuses what only the binder understands.
            }

            request.Body.Position = 0;
            context.HttpContext.Items[Key] = names;
            await next();
        }

        /// <summary>
        /// <c>false</c> when the names could not be read, so that nothing is saved by guessing. <paramref name="supplied"/> is
        /// <c>null</c> when the filter did not run (the action was called from code).
        /// </summary>
        public static bool TryGetSupplied(HttpContext context, out ISet<string> supplied)
        {
            supplied = null;
            if (context == null || !context.Items.TryGetValue(Key, out object names))
            {
                return true;
            }

            supplied = names as ISet<string>;
            return supplied != null;
        }
    }
}
