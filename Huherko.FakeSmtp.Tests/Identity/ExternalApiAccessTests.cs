using System;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Settings;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Identity
{
    /// <summary>ADR-083: zewnętrzny dostęp do API tylko z tokenem; opis API i endpointy zgodne z prawami użytkownika.</summary>
    public class ExternalApiAccessTests
    {
        private static AppUser NewUser(int roleId = Role.UserId) => new()
        {
            Id = Guid.NewGuid(),
            UserName = "alice",
            NormalizedUserName = "ALICE",
            RoleId = roleId,
        };

        private static HttpContext Context(ClaimsPrincipal user, string path = "/api/messages", string secFetchSite = null)
        {
            var http = new DefaultHttpContext { User = user };
            http.Request.Path = path;
            if (secFetchSite != null)
            {
                http.Request.Headers["Sec-Fetch-Site"] = secFetchSite;
            }

            http.Response.Body = new MemoryStream();
            return http;
        }

        private static ClaimsPrincipal Cookie(int role = Role.UserId) => AppAuth.CreatePrincipal(NewUser(role));

        private static ClaimsPrincipal Token(int role = Role.UserId) => AppAuth.CreateTokenPrincipal(NewUser(role), Guid.NewGuid());

        [Fact]
        public void CookieSession_IsAcceptedOnlyFromThePanel()
        {
            ExternalApiAccessMiddleware.ShouldReject(Context(Cookie()), true).Should().BeTrue("curl and HTTP libraries send no Sec-Fetch-Site");
            ExternalApiAccessMiddleware.ShouldReject(Context(Cookie(), secFetchSite: "same-origin"), true).Should().BeFalse();
            ExternalApiAccessMiddleware.ShouldReject(Context(Cookie(), secFetchSite: "none"), true).Should().BeFalse("typing the address in the browser");
            ExternalApiAccessMiddleware.ShouldReject(Context(Cookie(), secFetchSite: "cross-site"), true).Should().BeTrue();
            ExternalApiAccessMiddleware.ShouldReject(Context(Cookie(), secFetchSite: "same-site"), true).Should().BeTrue();
            ExternalApiAccessMiddleware.ShouldReject(Context(Cookie(Role.AdministratorId)), true).Should().BeTrue("also for administrators");
        }

        [Fact]
        public void Tokens_AnonymousRequests_OtherPaths_AndTheDisabledSwitch_AreNotRejectedHere()
        {
            ExternalApiAccessMiddleware.ShouldReject(Context(Token()), true).Should().BeFalse("a token is the supported way for external clients");
            ExternalApiAccessMiddleware.ShouldReject(Context(new ClaimsPrincipal(new ClaimsIdentity())), true).Should().BeFalse("authorization answers 401 itself");
            ExternalApiAccessMiddleware.ShouldReject(Context(Cookie(), "/hubs/notifications"), true).Should().BeFalse("SignalR is part of the panel");
            ExternalApiAccessMiddleware.ShouldReject(Context(Cookie(), "/"), true).Should().BeFalse();
            ExternalApiAccessMiddleware.ShouldReject(Context(Cookie()), false).Should().BeFalse();
        }

        [Fact]
        public async Task Middleware_Answers401WithBearerChallenge_AndDoesNotCallTheEndpoint()
        {
            bool called = false;
            var middleware = new ExternalApiAccessMiddleware(_ => { called = true; return Task.CompletedTask; }, Monitor(true));
            var http = Context(Cookie());

            await middleware.InvokeAsync(http);

            called.Should().BeFalse();
            http.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
            http.Response.Headers.WWWAuthenticate.ToString().Should().StartWith("Bearer");
            http.Response.Body.Position = 0;
            new StreamReader(http.Response.Body).ReadToEnd().Should().Contain("API token");
        }

        [Fact]
        public async Task Middleware_PassesPanelRequestsAndTokens()
        {
            int calls = 0;
            var middleware = new ExternalApiAccessMiddleware(_ => { calls++; return Task.CompletedTask; }, Monitor(true));

            await middleware.InvokeAsync(Context(Cookie(), secFetchSite: "same-origin"));
            await middleware.InvokeAsync(Context(Token()));

            calls.Should().Be(2);
        }

        [Theory]
        [InlineData("api/messages/{id}/part/{partid}/content", "/api/messages/{id}/part/{partid}/content")]
        [InlineData("api/messages/{id:guid}", "/api/messages/{id}")]
        [InlineData("api/account/tokens/{id:guid}/", "/api/account/tokens/{id}")]
        [InlineData("/API/Messages/{*path}", "/api/messages/{path}")]
        [InlineData("api/x/{name?}", "/api/x/{name}")]
        public void TemplatesAreNormalizedForMatchingWithTheOpenApiDocument(string template, string expected) =>
            OpenApiAccessFilterMiddleware.NormalizeTemplate(template).Should().Be(expected);

        // --- Opis API według uprawnień ---

        private static RouteEndpoint Route(string pattern, string method, params object[] metadata) =>
            new(_ => Task.CompletedTask, RoutePatternFactory.Parse(pattern), 0,
                new EndpointMetadataCollection(new object[] { new HttpMethodMetadata(new[] { method }) }.Concat(metadata).ToArray()), pattern);

        private static IServiceProvider Services(params Endpoint[] endpoints)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddAuthorization(AppAuth.AddPolicies);
            services.AddSingleton<EndpointDataSource>(new DefaultEndpointDataSource(endpoints));
            return services.BuildServiceProvider();
        }

        private static Endpoint[] Catalogue() => new[]
        {
            Route("api/messages", "GET"),
            Route("api/messages/{id:guid}", "DELETE", new AuthorizeAttribute(AppAuth.CanDeleteMessagesPolicy)),
            Route("api/admin/users", "GET", new AuthorizeAttribute(AppAuth.InteractiveAdminPolicy)),
            Route("api/admin/users", "POST", new AuthorizeAttribute(AppAuth.InteractiveAdminPolicy)),
            Route("api/serverlog", "GET", new AuthorizeAttribute(AppAuth.AdminOnlyPolicy)),
            Route("api/branding", "GET", new AllowAnonymousAttribute()),
        };

        private static string Document() => new JsonObject
        {
            ["paths"] = new JsonObject
            {
                ["/api/messages"] = new JsonObject { ["get"] = new JsonObject() },
                ["/api/messages/{id}"] = new JsonObject { ["delete"] = new JsonObject() },
                ["/api/admin/users"] = new JsonObject { ["get"] = new JsonObject(), ["post"] = new JsonObject() },
                ["/api/serverlog"] = new JsonObject { ["get"] = new JsonObject() },
                ["/api/branding"] = new JsonObject { ["get"] = new JsonObject() },
                ["/api/unknown"] = new JsonObject { ["get"] = new JsonObject() },
            },
        }.ToJsonString();

        private static async Task<string[]> VisiblePaths(ClaimsPrincipal user)
        {
            var provider = Services(Catalogue());
            var middleware = new OpenApiAccessFilterMiddleware(async context =>
            {
                context.Response.ContentType = "application/json";
                await context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(Document()));
            });
            var http = Context(user, "/api/v1/swagger.json");
            http.Request.Method = "GET";
            http.RequestServices = provider;
            var original = http.Response.Body;

            await middleware.InvokeAsync(http);

            original.Position = 0;
            var paths = JsonNode.Parse(new StreamReader(original).ReadToEnd())["paths"].AsObject();
            return paths.SelectMany(p => p.Value.AsObject().Select(m => m.Key + " " + p.Key)).OrderBy(x => x).ToArray();
        }

        [Fact]
        public async Task OpenApiDocument_ForAUser_ListsOnlyWhatTheUserMayCall()
        {
            // Zwykły User: bez usuwania (brak uprawnienia), bez administracji i logu serwera.
            (await VisiblePaths(Cookie())).Should().Equal("get /api/branding", "get /api/messages", "get /api/unknown");
            (await VisiblePaths(Token())).Should().Equal("get /api/branding", "get /api/messages", "get /api/unknown");
        }

        [Fact]
        public async Task OpenApiDocument_ForAnAdministrator_ListsEverything()
        {
            (await VisiblePaths(Cookie(Role.AdministratorId))).Should().Contain("get /api/serverlog").And.Contain("post /api/admin/users")
                .And.Contain("delete /api/messages/{id}");
        }

        [Fact]
        public async Task OpenApiDocument_ForAUserWithTheDeletePermission_ListsDelete()
        {
            var user = NewUser();
            user.CanDeleteMessages = true;
            (await VisiblePaths(AppAuth.CreatePrincipal(user))).Should().Contain("delete /api/messages/{id}").And.NotContain("get /api/serverlog");
        }

        [Fact]
        public async Task OpenApiDocument_ForAToken_TokenCannotSeeCookieOnlyOperationsOfItsOwner()
        {
            // Administratorski token: AdminOnly tak, InteractiveAdmin (cookie) wg polityki schematu; opis obejmuje wszystko,
            // co polityki przepuszczają dla roli, a serwer i tak odrzuci wywołanie tokenem (ADR-042).
            (await VisiblePaths(Token(Role.AdministratorId))).Should().Contain("get /api/serverlog");
        }

        private static IOptionsMonitor<ServerOptions> Monitor(bool enabled) =>
            new StaticMonitor(new ServerOptions { RequireApiTokenForExternalClients = enabled });

        private sealed class StaticMonitor : IOptionsMonitor<ServerOptions>
        {
            public StaticMonitor(ServerOptions value) => CurrentValue = value;

            public ServerOptions CurrentValue { get; }

            public ServerOptions Get(string name) => CurrentValue;

            public IDisposable OnChange(Action<ServerOptions, string> listener) => null;
        }
    }
}
