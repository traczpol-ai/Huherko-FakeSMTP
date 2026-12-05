using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>
    /// Globalny filtr MVC: żądania zmieniające stan (inne niż GET/HEAD/OPTIONS/TRACE) uwierzytelnione
    /// cookie sesji muszą mieć poprawny token antiforgery (nagłówek <c>X-XSRF-TOKEN</c>), inaczej 400.
    /// Ochrona CSRF działa niezależnie od <c>SameSite=Strict</c>. Akcje z <see cref="IgnoreAntiforgeryTokenAttribute"/>
    /// (logowanie, /setup) sprawdzają token samodzielnie. Przyszłe schematy bez cookie (token API) nie podlegają CSRF.
    /// </summary>
    public class CookieAntiforgeryFilter : IAsyncAuthorizationFilter, IOrderedFilter
    {
        private readonly IAntiforgery antiforgery;

        public CookieAntiforgeryFilter(IAntiforgery antiforgery)
        {
            this.antiforgery = antiforgery;
        }

        // Po filtrach autoryzacji MVC, tak jak AutoValidateAntiforgeryToken.
        public int Order => 1000;

        public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
        {
            if (!ShouldValidate(context))
            {
                return;
            }

            if (!await antiforgery.IsRequestValidAsync(context.HttpContext))
            {
                context.Result = new BadRequestObjectResult(new
                {
                    errors = new[] { "Brak lub nieprawidłowy token antiforgery. Odśwież stronę i spróbuj ponownie." },
                });
            }
        }

        internal static bool ShouldValidate(AuthorizationFilterContext context)
        {
            string method = context.HttpContext.Request.Method;
            if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method))
            {
                return false;
            }

            // Najbliższa polityka antiforgery na akcji/kontrolerze (np. [IgnoreAntiforgeryToken]) wygrywa.
            var policy = context.FindEffectivePolicy<IAntiforgeryPolicy>();
            if (policy is IgnoreAntiforgeryTokenAttribute)
            {
                return false;
            }

            var identity = context.HttpContext.User?.Identity;
            return identity?.IsAuthenticated == true
                   && string.Equals(identity.AuthenticationType, AppAuth.Scheme, StringComparison.Ordinal);
        }
    }
}
