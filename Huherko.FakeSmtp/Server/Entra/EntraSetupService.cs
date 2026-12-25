using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Huherko.FakeSmtp.Server.Audit;

namespace Huherko.FakeSmtp.Server.Entra
{
    public sealed class EntraSetupInfo
    {
        /// <summary>Whether the administrator can sign in with a code. Otherwise only the command is offered.</summary>
        public bool CodeSignInAvailable { get; set; }

        /// <summary>The redirect URI under the address in use, or null when Microsoft would not accept it (http outside localhost).</summary>
        public string RedirectUri { get; set; }
    }

    public sealed class EntraSetupInput
    {
        /// <summary>Name on the sign-in button. Empty = the domain of the administrator who signs in at Microsoft.</summary>
        public string Name { get; set; }

        public string RedirectUri { get; set; }
    }

    public sealed class EntraSetupStarted
    {
        public Guid Id { get; set; }

        /// <summary>The code to type at <see cref="VerificationUri"/>.</summary>
        public string UserCode { get; set; }

        public string VerificationUri { get; set; }

        /// <summary>Seconds until the code expires.</summary>
        public int ExpiresIn { get; set; }

        /// <summary>Seconds between two questions about the progress.</summary>
        public int Interval { get; set; }
    }

    public sealed class EntraSetupProgress
    {
        /// <summary>False while the administrator has not finished at Microsoft.</summary>
        public bool Completed { get; set; }

        public EntraTenantView Tenant { get; set; }

        /// <summary>Page at Microsoft where an administrator approves the application for the whole organisation.</summary>
        public string ConsentUrl { get; set; }
    }

    /// <summary>Running setups, in memory only: one per administrator, gone after a restart.</summary>
    public sealed class EntraSetupFlowStore
    {
        public sealed class Flow
        {
            public Guid Id { get; } = Guid.NewGuid();

            public EntraSetupInput Input { get; init; }

            public string DeviceCode { get; init; }

            public DateTimeOffset ExpiresAt { get; init; }

            public int Interval { get; set; }

            public DateTimeOffset NextPoll { get; set; }

            /// <summary>One question at a time, so that a code never creates two applications.</summary>
            public SemaphoreSlim Gate { get; } = new(1, 1);
        }

        private readonly ConcurrentDictionary<Guid, Flow> byUser = new();

        public void Set(Guid userId, Flow flow) => byUser[userId] = flow;

        public Flow Get(Guid userId, Guid id) => byUser.TryGetValue(userId, out Flow flow) && flow.Id == id ? flow : null;

        public bool Remove(Guid userId, Flow flow) => byUser.TryRemove(new(userId, flow));
    }

    public interface IEntraSetupService
    {
        bool IsAvailable { get; }

        Task<EntraOperationResult<EntraSetupStarted>> StartAsync(Guid userId, EntraSetupInput input, CancellationToken cancellationToken = default);

        /// <summary>Asks Microsoft whether the administrator has finished; if so, creates the application and the tenant.</summary>
        Task<EntraOperationResult<EntraSetupProgress>> PollAsync(Guid userId, Guid id, CancellationToken cancellationToken = default);

        void Cancel(Guid userId, Guid id);
    }

    /// <summary>
    /// Creates the application in the customer's tenant and the tenant entry here (ADR-100). The administrator signs in at Microsoft
    /// with a code; the token of that sign-in is used for one request and then dropped.
    /// </summary>
    public sealed class EntraSetupService : IEntraSetupService
    {
        public const string CallbackPath = "/api/account/entra/callback";

        private readonly IEntraAppRegistrationClient microsoft;
        private readonly IEntraSignInService entra;
        private readonly EntraSetupFlowStore flows;
        private readonly IAuditLog audit;
        private readonly TimeProvider clock;

        public EntraSetupService(IEntraAppRegistrationClient microsoft, IEntraSignInService entra, EntraSetupFlowStore flows,
            IAuditLog audit = null, TimeProvider clock = null)
        {
            this.microsoft = microsoft;
            this.entra = entra;
            this.flows = flows;
            this.audit = audit ?? NullAuditLog.Instance;
            this.clock = clock ?? TimeProvider.System;
        }

        public bool IsAvailable => microsoft.IsAvailable;

        public async Task<EntraOperationResult<EntraSetupStarted>> StartAsync(Guid userId, EntraSetupInput input, CancellationToken cancellationToken = default)
        {
            if (!microsoft.IsAvailable)
            {
                return EntraOperationResult<EntraSetupStarted>.Fail("The sign-in with a code is not configured on this server. Use the command instead.");
            }

            string redirectUri = input?.RedirectUri?.Trim();
            if (string.IsNullOrEmpty(redirectUri))
            {
                return EntraOperationResult<EntraSetupStarted>.Fail(
                    "The redirect URI is required. Microsoft accepts only https addresses (http only for localhost), so open the panel over HTTPS or type the https address.");
            }

            if (!redirectUri.EndsWith(CallbackPath, StringComparison.Ordinal))
            {
                return EntraOperationResult<EntraSetupStarted>.Fail($"The redirect URI must end with {CallbackPath}.");
            }

            var prepared = new EntraSetupInput { Name = input.Name?.Trim(), RedirectUri = redirectUri };

            // Checked before anything is created at Microsoft. Tenant and client are not known yet, hence the stand-ins.
            var errors = await entra.ValidateNewTenantAsync(ToTenant(prepared, Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"),
                string.IsNullOrEmpty(prepared.Name) ? Guid.NewGuid().ToString("N") : prepared.Name), cancellationToken);
            if (errors.Count > 0)
            {
                return EntraOperationResult<EntraSetupStarted>.Fail(errors.ToArray());
            }

            EntraDeviceCode code = await microsoft.RequestDeviceCodeAsync(cancellationToken);
            if (code == null)
            {
                return EntraOperationResult<EntraSetupStarted>.Fail("Microsoft could not be reached or refused the request. The server needs access to login.microsoftonline.com and graph.microsoft.com.");
            }

            DateTimeOffset now = clock.GetUtcNow();
            var flow = new EntraSetupFlowStore.Flow
            {
                Input = prepared,
                DeviceCode = code.DeviceCode,
                ExpiresAt = now.AddSeconds(code.ExpiresIn),
                Interval = Math.Max(1, code.Interval),
                NextPoll = now.AddSeconds(Math.Max(1, code.Interval)),
            };
            flows.Set(userId, flow);
            return EntraOperationResult<EntraSetupStarted>.Ok(new EntraSetupStarted
            {
                Id = flow.Id,
                UserCode = code.UserCode,
                VerificationUri = code.VerificationUri,
                ExpiresIn = code.ExpiresIn,
                Interval = flow.Interval,
            });
        }

        public async Task<EntraOperationResult<EntraSetupProgress>> PollAsync(Guid userId, Guid id, CancellationToken cancellationToken = default)
        {
            EntraSetupFlowStore.Flow flow = flows.Get(userId, id);
            if (flow == null)
            {
                return EntraOperationResult<EntraSetupProgress>.Missing();
            }

            if (!await flow.Gate.WaitAsync(0, cancellationToken))
            {
                return Waiting();
            }

            try
            {
                if (flows.Get(userId, id) == null)
                {
                    return EntraOperationResult<EntraSetupProgress>.Missing(); // finished by another request in the meantime
                }

                DateTimeOffset now = clock.GetUtcNow();
                if (now >= flow.ExpiresAt)
                {
                    return End(userId, flow, "The code has expired. Start again.");
                }

                if (now < flow.NextPoll)
                {
                    return Waiting();
                }

                EntraSetupToken token = await microsoft.RedeemDeviceCodeAsync(flow.DeviceCode, cancellationToken);
                switch (token.Outcome)
                {
                    case EntraTokenOutcome.SlowDown:
                        flow.Interval += 5;
                        flow.NextPoll = clock.GetUtcNow().AddSeconds(flow.Interval);
                        return Waiting();
                    case EntraTokenOutcome.Pending:
                        flow.NextPoll = clock.GetUtcNow().AddSeconds(flow.Interval);
                        return Waiting();
                    case EntraTokenOutcome.Declined:
                        return End(userId, flow, "The request was declined at Microsoft. Nothing was created.");
                    case EntraTokenOutcome.Expired:
                        return End(userId, flow, "The code has expired. Start again.");
                    case EntraTokenOutcome.Failed:
                        return End(userId, flow, "Microsoft did not complete the sign-in. Your organisation may block the sign-in with a code; use the command instead.");
                }

                // The code is used up. A closed browser must not stop the rest, or the application would exist only at Microsoft.
                flows.Remove(userId, flow);
                return await CreateAsync(flow.Input, token);
            }
            finally
            {
                flow.Gate.Release();
            }
        }

        public void Cancel(Guid userId, Guid id)
        {
            if (flows.Get(userId, id) is { } flow)
            {
                flows.Remove(userId, flow);
            }
        }

        private async Task<EntraOperationResult<EntraSetupProgress>> CreateAsync(EntraSetupInput input, EntraSetupToken token)
        {
            string name = string.IsNullOrEmpty(input.Name) ? DefaultName(token) : input.Name;
            var errors = await entra.ValidateNewTenantAsync(ToTenant(input, token.TenantId, Guid.NewGuid().ToString("D"), name));
            if (errors.Count > 0)
            {
                return EntraOperationResult<EntraSetupProgress>.Fail(errors.Append("Nothing was created at Microsoft.").ToArray());
            }

            string displayName = "Huherko FakeSMTP (" + new Uri(input.RedirectUri).Host + ")";
            EntraRegisteredApp app = await microsoft.CreateApplicationAsync(token.AccessToken, displayName, input.RedirectUri, CancellationToken.None);
            if (app.Error != null)
            {
                return EntraOperationResult<EntraSetupProgress>.Fail(app.Error);
            }

            await audit.RecordAsync(new AuditEntry(AuditActions.EntraAppRegistered).With("tenantId", token.TenantId).With("clientId", app.ClientId));
            EntraOperationResult<EntraTenantView> saved = await entra.CreateTenantAsync(ToTenant(input, token.TenantId, app.ClientId, name));
            if (!saved.Succeeded)
            {
                return EntraOperationResult<EntraSetupProgress>.Fail(saved.Errors
                    .Append($"The application exists at Microsoft. Add the tenant by hand: Tenant ID {token.TenantId}, Client ID {app.ClientId}.").ToArray());
            }

            return EntraOperationResult<EntraSetupProgress>.Ok(new EntraSetupProgress
            {
                Completed = true,
                Tenant = saved.Value,
                ConsentUrl = ConsentUrl(token.TenantId, app.ClientId, input.RedirectUri),
            });
        }

        /// <summary>After the approval Microsoft returns to the redirect URI; <see cref="ConsentState"/> tells the callback that nobody signs in.</summary>
        public const string ConsentState = "consent";

        internal static string ConsentUrl(string tenantId, string clientId, string redirectUri) =>
            $"https://login.microsoftonline.com/{tenantId}/adminconsent?client_id={clientId}&state={ConsentState}&redirect_uri={Uri.EscapeDataString(redirectUri)}";

        private static string DefaultName(EntraSetupToken token)
        {
            string domain = token.UserName?.Split('@').Last();
            return string.IsNullOrEmpty(domain) || domain.Length > 100 ? "Microsoft" : domain;
        }

        private static EntraTenantInput ToTenant(EntraSetupInput input, string tenantId, string clientId, string name) =>
            new() { Name = name, TenantId = tenantId, ClientId = clientId, RedirectUri = input.RedirectUri, IsEnabled = true };

        private static EntraOperationResult<EntraSetupProgress> Waiting() => EntraOperationResult<EntraSetupProgress>.Ok(new EntraSetupProgress());

        private EntraOperationResult<EntraSetupProgress> End(Guid userId, EntraSetupFlowStore.Flow flow, string message)
        {
            flows.Remove(userId, flow);
            return EntraOperationResult<EntraSetupProgress>.Fail(message);
        }
    }
}
