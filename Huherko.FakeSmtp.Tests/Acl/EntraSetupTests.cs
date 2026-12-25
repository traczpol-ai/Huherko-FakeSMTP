using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Entra;
using Huherko.FakeSmtp.Tests.TestHelpers;
using Xunit;

namespace Huherko.FakeSmtp.Tests.Acl
{
    /// <summary>ADR-100: the setup that creates the application at Microsoft, against a simulated Microsoft.</summary>
    public class EntraSetupTests : IDisposable
    {
        private const string SetupClient = "99999999-9999-9999-9999-999999999999";
        private const string Tenant = "11111111-1111-1111-1111-111111111111";
        private const string NewClient = "22222222-2222-2222-2222-222222222222";
        private const string Redirect = "https://mail.example/api/account/entra/callback";
        private static readonly Guid Admin = Guid.NewGuid();

        private readonly AclWorld world = new();
        private readonly FakeMicrosoft microsoft = new();
        private readonly EntraSetupFlowStore flows = new();
        private readonly ManualClock clock = new();

        public void Dispose() => world.Dispose();

        private sealed class ManualClock : TimeProvider
        {
            public DateTimeOffset Now { get; set; } = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

            public override DateTimeOffset GetUtcNow() => Now;
        }

        private sealed class FakeMicrosoft : HttpMessageHandler
        {
            public List<(string Url, string Body, string Authorization)> Requests { get; } = new();

            public Queue<string> TokenErrors { get; } = new();

            public HttpStatusCode GraphStatus { get; set; } = HttpStatusCode.Created;

            public int Created => Requests.Count(r => r.Url.StartsWith("https://graph.microsoft.com/", StringComparison.Ordinal));

            public int TokenRequests => Requests.Count(r => r.Url.EndsWith("/token", StringComparison.Ordinal));

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string url = request.RequestUri.ToString();
                Requests.Add((url, await request.Content.ReadAsStringAsync(cancellationToken), request.Headers.Authorization?.ToString()));
                if (url.EndsWith("/devicecode", StringComparison.Ordinal))
                {
                    return Answer(HttpStatusCode.OK, new { device_code = "device-secret", user_code = "ABCD1234", verification_uri = "https://microsoft.com/devicelogin", expires_in = 900, interval = 5 });
                }

                if (url.EndsWith("/token", StringComparison.Ordinal))
                {
                    if (TokenErrors.TryDequeue(out string error))
                    {
                        return Answer(HttpStatusCode.BadRequest, new { error });
                    }

                    string idToken = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(claims: new[]
                    {
                        new Claim("tid", Tenant), new Claim("preferred_username", "admin@contoso.example"),
                    }));
                    return Answer(HttpStatusCode.OK, new { access_token = "graph-token", id_token = idToken });
                }

                return Answer(GraphStatus, new { appId = NewClient });
            }

            private static HttpResponseMessage Answer(HttpStatusCode status, object body) =>
                new(status) { Content = new StringContent(JsonSerializer.Serialize(body)) };
        }

        private EntraSignInService Entra() => new(world.NewContext(), Substitute.For<IEntraOidcClient>(), world.AuditLogFor());

        private EntraSetupService Setup(string clientId = SetupClient)
        {
            IConfiguration configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string> { ["Entra:SetupClientId"] = clientId }).Build();
            var client = new EntraAppRegistrationClient(configuration, NullLogger<EntraAppRegistrationClient>.Instance, new HttpClient(microsoft));
            return new EntraSetupService(client, Entra(), flows, world.AuditLogFor(), clock);
        }

        private async Task<Guid> Start(string name = null)
        {
            var started = await Setup().StartAsync(Admin, new EntraSetupInput { Name = name, RedirectUri = Redirect });
            started.Succeeded.Should().BeTrue(string.Join(";", started.Errors));
            started.Value.UserCode.Should().Be("ABCD1234");
            return started.Value.Id;
        }

        private Task<EntraOperationResult<EntraSetupProgress>> PollLater(Guid id, int seconds = 5)
        {
            clock.Now = clock.Now.AddSeconds(seconds);
            return Setup().PollAsync(Admin, id);
        }

        [Fact]
        public async Task Setup_CreatesTheApplicationAndTheTenant_AfterTheSignInAtMicrosoft()
        {
            microsoft.TokenErrors.Enqueue("authorization_pending");
            Guid id = await Start();

            (await PollLater(id)).Value.Completed.Should().BeFalse();
            var done = await PollLater(id);

            done.Succeeded.Should().BeTrue(string.Join(";", done.Errors));
            done.Value.Completed.Should().BeTrue();
            done.Value.Tenant.Name.Should().Be("contoso.example", "an empty name becomes the domain of the administrator");
            done.Value.ConsentUrl.Should().StartWith($"https://login.microsoftonline.com/{Tenant}/adminconsent?client_id={NewClient}")
                .And.EndWith(Uri.EscapeDataString(Redirect));
            var tenant = (await Entra().ListTenantViewsAsync()).Single();
            (tenant.TenantId, tenant.ClientId, tenant.RedirectUri, tenant.IsEnabled).Should().Be((Tenant, NewClient, Redirect, true));

            var graph = microsoft.Requests.Last();
            graph.Url.Should().Be("https://graph.microsoft.com/v1.0/applications");
            graph.Authorization.Should().Be("Bearer graph-token");
            JsonElement app = JsonDocument.Parse(graph.Body).RootElement;
            app.GetProperty("displayName").GetString().Should().Be("Huherko FakeSMTP (mail.example)");
            app.GetProperty("signInAudience").GetString().Should().Be("AzureADMyOrg");
            app.GetProperty("publicClient").GetProperty("redirectUris")[0].GetString().Should().Be(Redirect);
            app.GetProperty("requiredResourceAccess")[0].GetProperty("resourceAccess").GetArrayLength().Should().Be(3);
            Uri.UnescapeDataString(microsoft.Requests[0].Body).Replace('+', ' ').Should().Contain("scope=openid profile https://graph.microsoft.com/AppRegistration.Create");

            world.AuditEvents().Should().Contain(e => e.Action == AuditActions.EntraAppRegistered);
            world.AuditEvents().Should().Contain(e => e.Action == AuditActions.EntraTenantCreated);
            (await PollLater(id)).NotFound.Should().BeTrue("a code creates one application only");
            microsoft.Created.Should().Be(1);
        }

        [Fact]
        public async Task Polling_KeepsTheIntervalOfMicrosoft()
        {
            microsoft.TokenErrors.Enqueue("slow_down");
            Guid id = await Start();
            (await PollLater(id, 1)).Value.Completed.Should().BeFalse();
            microsoft.TokenRequests.Should().Be(0, "the interval has not passed");
            await PollLater(id);
            microsoft.TokenRequests.Should().Be(1);
            await PollLater(id, 6);
            microsoft.TokenRequests.Should().Be(1, "slow_down adds five seconds");
            (await PollLater(id, 5)).Value.Completed.Should().BeTrue();
        }

        [Theory]
        [InlineData("authorization_declined", "declined")]
        [InlineData("expired_token", "expired")]
        [InlineData("invalid_grant", "use the command")]
        public async Task Refusals_EndTheSetup_AndCreateNothing(string error, string message)
        {
            microsoft.TokenErrors.Enqueue(error);
            Guid id = await Start();
            (await PollLater(id)).Errors.Single().Should().Contain(message);
            (await PollLater(id)).NotFound.Should().BeTrue();
            microsoft.Created.Should().Be(0);
        }

        [Fact]
        public async Task ExpiredCancelledAndForeignSetups_CreateNothing()
        {
            Guid expired = await Start();
            (await PollLater(expired, 900)).Errors.Single().Should().Contain("expired");

            Guid cancelled = await Start();
            Setup().Cancel(Admin, cancelled);
            (await PollLater(cancelled)).NotFound.Should().BeTrue();

            Guid foreign = await Start();
            clock.Now = clock.Now.AddSeconds(5);
            (await Setup().PollAsync(Guid.NewGuid(), foreign)).NotFound.Should().BeTrue("the setup belongs to the administrator who started it");
            microsoft.TokenRequests.Should().Be(0);
        }

        [Fact]
        public async Task KnownTenant_IsRefusedBeforeAnythingIsCreatedAtMicrosoft()
        {
            (await Entra().CreateTenantAsync(new EntraTenantInput { Name = "Contoso", TenantId = Tenant, ClientId = NewClient })).Succeeded.Should().BeTrue();
            (await PollLater(await Start("Second"))).Errors.Should().Contain("This Tenant ID is already configured.");
            microsoft.Created.Should().Be(0);
        }

        [Fact]
        public async Task GraphRefusal_ExplainsTheMissingRole_AndSavesNothing()
        {
            microsoft.GraphStatus = HttpStatusCode.Forbidden;
            (await PollLater(await Start())).Errors.Single().Should().Contain("Application Developer");
            (await Entra().ListTenantViewsAsync()).Should().BeEmpty();
        }

        [Fact]
        public async Task WrongInput_AndAMissingSetupApplication_NeverReachMicrosoft()
        {
            foreach (string uri in new[] { null, "http://mail.example/api/account/entra/callback", "https://mail.example/other" })
            {
                (await Setup().StartAsync(Admin, new EntraSetupInput { RedirectUri = uri })).Succeeded.Should().BeFalse(uri);
            }

            Setup(clientId: null).IsAvailable.Should().BeTrue("without a setting the application of Microsoft is used");
            Setup(clientId: "not-a-guid").IsAvailable.Should().BeFalse();
            (await Setup(clientId: "not-a-guid").StartAsync(Admin, new EntraSetupInput { RedirectUri = Redirect })).Errors.Single().Should().Contain("command");
            microsoft.Requests.Should().BeEmpty();
        }
    }
}
