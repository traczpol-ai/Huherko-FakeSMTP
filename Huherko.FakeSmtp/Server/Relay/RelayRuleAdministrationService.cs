using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server.Acl;
using Huherko.FakeSmtp.Server.Audit;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.Server.Relay
{
    /// <summary>
    /// Odczyt, zapis i test reguł relay przez administratora (ADR-048). Zapis zastępuje całą listę w jednej transakcji
    /// (kolejność z listy = kolejność sprawdzania); wartości przechodzą przez <see cref="RelayRuleValueNormalizer"/>.
    /// Reguły nie są cache'owane, więc zmiana działa od następnej wiadomości.
    /// </summary>
    public interface IRelayRuleAdministrationService
    {
        Task<RelayRulesView> GetAsync(CancellationToken cancellationToken = default);

        Task<RelayRulesResult> ReplaceAsync(Guid actorId, RelayRulesInput input, CancellationToken cancellationToken = default);

        /// <summary>„Co by się stało”: decyzje dla wiadomości z bazy albo podanych danych, dla zapisanych albo podanych reguł.</summary>
        Task<RelayRulesResult> TestAsync(RelayRuleTestInput input, CancellationToken cancellationToken = default);
    }

    public enum RelayRulesOutcome
    {
        Succeeded,
        Invalid,
        Conflict,
        NotFound,
    }

    public sealed class RelayRulesResult
    {
        public RelayRulesOutcome Outcome { get; init; }
        public IDictionary<string, string[]> Errors { get; init; } = new Dictionary<string, string[]>();
        public RelayRulesView Rules { get; init; }
        public RelayRuleTestView Test { get; init; }
        public bool Succeeded => Outcome == RelayRulesOutcome.Succeeded;
    }

    public sealed class RelayRulesInput
    {
        public string ExpectedVersion { get; set; }
        public List<RelayRuleInput> Rules { get; set; }
    }

    public sealed class RelayRuleInput
    {
        public string Name { get; set; }
        public bool? IsEnabled { get; set; }

        /// <summary><c>FORWARD</c> (domyślnie), <c>REDIRECT</c> albo <c>BLOCK</c>.</summary>
        public string Action { get; set; }

        /// <summary><c>AUTOMATIC</c> (domyślnie), <c>MANUAL</c> albo <c>BOTH</c>.</summary>
        public string Scope { get; set; }

        /// <summary>Adresy docelowe dla <c>REDIRECT</c>.</summary>
        public List<string> RedirectTo { get; set; }

        /// <summary>Id istniejącej reguły (z odczytu): pozwala zachować jej hasło, gdy <see cref="TargetPassword"/> jest puste.</summary>
        public long? Id { get; set; }

        /// <summary>Serwer SMTP, do którego wysyła reguła: IP albo nazwa DNS. Wymagany dla FORWARD i REDIRECT (ADR-090).</summary>
        public string TargetHost { get; set; }

        /// <summary>Login do serwera docelowego; puste = bez uwierzytelnienia.</summary>
        public string TargetLogin { get; set; }

        /// <summary>Hasło do serwera docelowego; puste przy niezmienionym loginie = zachowaj dotychczasowe hasło reguły.</summary>
        public string TargetPassword { get; set; }

        /// <summary>Adres nadawcy używany przy wysyłce przez tę regułę; puste = oryginalny nadawca.</summary>
        public string SenderAddress { get; set; }

        /// <summary>Port serwera docelowego (domyślnie 25).</summary>
        public int? TargetPort { get; set; }

        /// <summary><c>None</c>, <c>Auto</c> (domyślnie), <c>SslOnConnect</c>, <c>StartTls</c> albo <c>StartTlsWhenAvailable</c>.</summary>
        public string TargetTlsMode { get; set; }

        public List<RelayRuleConditionInput> Conditions { get; set; }

        /// <summary>
        /// ADR-057: warunki jako wyrażenie z AND, OR i nawiasami (np. <c>SENDER_DOMAIN = a.com AND (SOURCE_IP = 10.0.0.1 OR RECIPIENT_DOMAIN IN partners)</c>).
        /// Wykluczone z <see cref="Conditions"/>: podaje się jedno albo drugie.
        /// </summary>
        public string Expression { get; set; }
    }

    public sealed class RelayRuleConditionInput
    {
        public string Type { get; set; }
        public string Value { get; set; }
    }

    public sealed class RelayRulesView
    {
        public string Version { get; init; }

        /// <summary>Zgoda administratora na relay (<c>RelayOptions.Enabled</c>).</summary>
        public bool RelayEnabled { get; init; }

        /// <summary>Zgoda i skonfigurowany serwer SMTP.</summary>
        public bool ExternalDeliveryAllowed { get; init; }

        /// <summary>Dawne <c>AutomaticEmails</c>/<c>AutomaticRelayExpression</c> są ustawione, ale ignorowane.</summary>
        public bool LegacyAutoRelaySettingsIgnored { get; init; }


        public IReadOnlyList<RelayRuleView> Rules { get; init; }
    }

    public sealed class RelayRuleView
    {
        public long Id { get; init; }
        public string Name { get; init; }
        public bool IsEnabled { get; init; }
        public string Action { get; init; }
        public string Scope { get; init; }
        public IReadOnlyList<string> RedirectTo { get; init; }
        public string TargetHost { get; init; }
        public int? TargetPort { get; init; }
        public string TargetTlsMode { get; init; }
        public string TargetLogin { get; init; }

        /// <summary>Czy reguła ma zapisane hasło (samo hasło nigdy nie jest zwracane).</summary>
        public bool HasTargetPassword { get; init; }

        public string SenderAddress { get; init; }
        public IReadOnlyList<RelayRuleConditionView> Conditions { get; init; }

        /// <summary>Kanoniczne wyrażenie warunków (dla reguł zapisanych w dawnym modelu - równoważne).</summary>
        public string Expression { get; init; }

        /// <summary>Ostrzeżenia, np. reguła zasłonięta przez wcześniejszą o tych samych warunkach.</summary>
        public IReadOnlyList<string> Warnings { get; init; }
    }

    public sealed class RelayRuleConditionView
    {
        public string Type { get; init; }
        public string Value { get; init; }
    }

    public sealed class RelayRuleTestInput
    {
        /// <summary>Wiadomość z bazy; gdy podana, pola poniżej opisujące wiadomość są ignorowane (poza <see cref="Recipients"/>).</summary>
        public Guid? MessageId { get; set; }

        public string Sender { get; set; }
        public List<string> Recipients { get; set; }
        public string ClientIp { get; set; }
        public string ClientName { get; set; }

        /// <summary>Nagłówki <c>Received</c> do sprawdzenia (surowy tekst, jeden lub więcej nagłówków).</summary>
        public string ReceivedHeaders { get; set; }

        /// <summary><c>AUTOMATIC</c> (domyślnie) albo <c>MANUAL</c>.</summary>
        public string Mode { get; set; }

        /// <summary>Reguły do sprawdzenia bez zapisu; <c>null</c> = zapisane reguły.</summary>
        public List<RelayRuleInput> Rules { get; set; }
    }

    public sealed class RelayRuleTestView
    {
        public string Mode { get; init; }
        public bool RelayEnabled { get; init; }
        public RelayRuleTestFacts Facts { get; init; }
        public IReadOnlyList<RelayRuleTestDecision> Decisions { get; init; }
    }

    public sealed class RelayRuleTestFacts
    {
        public IReadOnlyList<string> SenderAddresses { get; init; }
        public IReadOnlyList<string> SenderDomains { get; init; }
        public string ClientIp { get; init; }
        public string ClientName { get; init; }
        public IReadOnlyList<string> ReceivedHosts { get; init; }
        public IReadOnlyList<string> ReceivedIps { get; init; }
    }

    public sealed class RelayRuleTestDecision
    {
        public string Recipient { get; init; }

        /// <summary>Pozycja pasującej reguły na liście (od 0) albo <c>null</c>.</summary>
        public int? RuleIndex { get; init; }

        public string RuleName { get; init; }

        /// <summary><c>FORWARD</c>, <c>REDIRECT</c>, <c>BLOCK</c> albo <c>NO_MATCH</c> (blokada domyślna).</summary>
        public string Action { get; init; }

        public IReadOnlyList<string> Targets { get; init; }

        /// <summary>Serwer docelowy (<c>host:port</c>) albo <c>null</c> = serwer z ustawień relay.</summary>
        public string Server { get; init; }
    }

    /// <inheritdoc />
    public class RelayRuleAdministrationService : IRelayRuleAdministrationService
    {
        public const int MaxRules = 200;
        public const int MaxConditionsPerRule = 50;
        public const int MaxRedirectTargets = 20;
        public const int MaxTestRecipients = 50;

        private static readonly SemaphoreSlim WriteLock = new(1, 1);

        private readonly FakeSmtpDbContext dbContext;
        private readonly IOptionsMonitor<RelayOptions> relayOptions;
        private readonly IAuditLog audit;
        private readonly ILogger<RelayRuleAdministrationService> logger;
        private readonly Listeners.ListenerManager listeners;

        public RelayRuleAdministrationService(FakeSmtpDbContext dbContext, IOptionsMonitor<RelayOptions> relayOptions,
            IAuditLog audit = null, ILogger<RelayRuleAdministrationService> logger = null, Listeners.ListenerManager listeners = null)
        {
            this.listeners = listeners;
            this.dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
            this.relayOptions = relayOptions;
            this.audit = audit ?? NullAuditLog.Instance;
            this.logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<RelayRuleAdministrationService>.Instance;
        }

        public static IReadOnlyList<string> ConditionTypeNames { get; } = Enum.GetNames<RelayRuleConditionType>();
        public static IReadOnlyList<string> ActionNames { get; } = Enum.GetNames<RelayRuleAction>();
        public static IReadOnlyList<string> ScopeNames { get; } = Enum.GetNames<RelayRuleScope>();

        public async Task<RelayRulesView> GetAsync(CancellationToken cancellationToken = default) =>
            ToView(await LoadAsync(cancellationToken));

        public async Task<RelayRulesResult> ReplaceAsync(Guid actorId, RelayRulesInput input, CancellationToken cancellationToken = default)
        {
            var errors = new Dictionary<string, string[]>();
            List<RelayRule> parsed = Parse(input?.Rules, "rules", errors);
            if (errors.Count == 0)
            {
                await ValidateGroupReferencesAsync(parsed, "rules", errors, cancellationToken);
                for (int i = 0; i < parsed.Count; i++)
                {
                    // S11-031: such a rule could be saved and was refused only when a message was to be sent.
                    if (OwnListenerTarget.Matches(listeners, parsed[i].TargetHost, parsed[i].TargetPort ?? RelayRuleValueNormalizer.DefaultTargetPort))
                    {
                        errors[$"rules[{i}].targetHost"] = new[] { OwnListenerTarget.Message(parsed[i].TargetHost, parsed[i].TargetPort ?? RelayRuleValueNormalizer.DefaultTargetPort) };
                    }
                }
            }

            if (errors.Count > 0)
            {
                return new RelayRulesResult { Outcome = RelayRulesOutcome.Invalid, Errors = errors };
            }

            await WriteLock.WaitAsync(cancellationToken);
            try
            {
                await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
                List<RelayRule> existing = await dbContext.RelayRules.Include(r => r.Conditions).ToListAsync(cancellationToken);
                string currentVersion = ComputeVersion(existing);
                if (!string.IsNullOrEmpty(input.ExpectedVersion) && !string.Equals(input.ExpectedVersion, currentVersion, StringComparison.Ordinal))
                {
                    return new RelayRulesResult
                    {
                        Outcome = RelayRulesOutcome.Conflict,
                        Errors = new Dictionary<string, string[]>
                        {
                            ["expectedVersion"] = new[] { "The relay rules have changed since they were read. Refresh them and save again." },
                        },
                        Rules = ToView(existing),
                    };
                }

                // Puste hasło przy tym samym loginie: zachowaj hasło istniejącej reguły o tym Id.
                for (int i = 0; i < parsed.Count; i++)
                {
                    RelayRule rule = parsed[i];
                    long? id = input.Rules[i]?.Id;
                    if (rule.TargetLogin != null && rule.TargetPassword == null && id.HasValue)
                    {
                        RelayRule previous = existing.FirstOrDefault(e => e.Id == id.Value);
                        if (previous != null && string.Equals(previous.TargetLogin, rule.TargetLogin, StringComparison.Ordinal))
                        {
                            // S11-011: the stored password belongs to one server. It is never returned by the API, so it must not be possible
                            // to read it by pointing the rule at another server either.
                            if (!string.IsNullOrEmpty(previous.TargetPassword) && previous.TargetHost != null
                                && !string.Equals(previous.TargetHost, rule.TargetHost, StringComparison.OrdinalIgnoreCase))
                            {
                                return new RelayRulesResult
                                {
                                    Outcome = RelayRulesOutcome.Invalid,
                                    Errors = new Dictionary<string, string[]>
                                    {
                                        [$"rules[{i}].targetPassword"] = new[] { "The target server has changed. Enter the password for the new server again." },
                                    },
                                };
                            }

                            rule.TargetPassword = previous.TargetPassword;
                        }
                    }
                }

                List<string> before = Describe(existing);
                dbContext.RelayRuleConditions.RemoveRange(existing.SelectMany(r => r.Conditions));
                dbContext.RelayRules.RemoveRange(existing);
                await dbContext.SaveChangesAsync(cancellationToken);

                dbContext.RelayRules.AddRange(parsed);
                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                List<RelayRule> saved = await LoadAsync(cancellationToken);
                List<string> after = Describe(saved);
                logger.LogInformation("Administrator {ActorId} replaced relay rules: {RuleCount} rules ({EnabledCount} enabled)",
                    actorId, saved.Count, saved.Count(r => r.IsEnabled));

                await audit.RecordAsync(new AuditEntry(AuditActions.RelayRulesReplaced)
                    .Actor(actorId == Guid.Empty ? null : actorId, null)
                    .Target(AuditTargets.RelayRules, null, "relay rules")
                    .With("previousVersion", currentVersion)
                    .With("version", ComputeVersion(saved))
                    .With("ruleCount", saved.Count)
                    .With("enabledRuleCount", saved.Count(r => r.IsEnabled))
                    .With("added", after.Except(before, StringComparer.Ordinal).ToList())
                    .With("removed", before.Except(after, StringComparer.Ordinal).ToList()));

                return new RelayRulesResult { Outcome = RelayRulesOutcome.Succeeded, Rules = ToView(saved) };
            }
            finally
            {
                WriteLock.Release();
            }
        }

        public async Task<RelayRulesResult> TestAsync(RelayRuleTestInput input, CancellationToken cancellationToken = default)
        {
            input ??= new RelayRuleTestInput();
            var errors = new Dictionary<string, string[]>();

            RelayMode mode = RelayMode.Automatic;
            if (!string.IsNullOrWhiteSpace(input.Mode) && (!Enum.TryParse(input.Mode.Trim(), true, out mode) || !Enum.IsDefined(mode) || int.TryParse(input.Mode, out _)))
            {
                errors["mode"] = new[] { "The mode must be AUTOMATIC or MANUAL." };
            }

            List<RelayRule> source = input.Rules != null
                ? Parse(input.Rules, "rules", errors)
                : await LoadAsync(cancellationToken);
            if (input.Rules != null && errors.Count == 0)
            {
                await ValidateGroupReferencesAsync(source, "rules", errors, cancellationToken);
            }

            RelayGroupResolver groups = errors.Count == 0 ? EfRelayRuleProvider.LoadGroups(dbContext, source) : RelayGroupResolver.Empty;
            var enabled = source.Select((r, i) => (Snapshot: RelayRuleSnapshot.From(r, groups), Index: i, r.IsEnabled))
                .Where(x => x.IsEnabled).ToList();
            List<RelayRuleSnapshot> rules = enabled.Select(x => x.Snapshot).ToList();
            var indexByRule = enabled.ToDictionary(x => x.Snapshot, x => x.Index);

            RelayMessageFacts facts;
            List<string> recipients = (input.Recipients ?? new List<string>()).Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()).ToList();
            if (recipients.Count > MaxTestRecipients)
            {
                errors["recipients"] = new[] { $"At most {MaxTestRecipients} recipients." };
            }

            if (input.MessageId.HasValue)
            {
                Message message = await dbContext.Messages.AsNoTracking().Include(m => m.Recipients)
                    .SingleOrDefaultAsync(m => m.Id == input.MessageId.Value, cancellationToken);
                if (message == null)
                {
                    return new RelayRulesResult { Outcome = RelayRulesOutcome.NotFound };
                }

                facts = RelayMessageFacts.FromMessage(message);
                if (recipients.Count == 0)
                {
                    recipients = message.Recipients.Where(r => r.IsDelivered).Select(r => r.Address).ToList();
                    if (recipients.Count == 0)
                    {
                        recipients = MessageAclDataBuilder.SplitLegacyAddressList(message.DeliveredTo ?? message.To).ToList();
                    }
                }
            }
            else
            {
                facts = BuildFacts(input, errors);
            }

            if (errors.Count > 0)
            {
                return new RelayRulesResult { Outcome = RelayRulesOutcome.Invalid, Errors = errors };
            }

            if (recipients.Count == 0)
            {
                errors["recipients"] = new[] { "Provide at least one recipient." };
                return new RelayRulesResult { Outcome = RelayRulesOutcome.Invalid, Errors = errors };
            }

            var decisions = recipients
                .Select(r => RelayRuleEngine.Decide(rules, facts, r, mode))
                .Select(d => new RelayRuleTestDecision
                {
                    Recipient = d.Recipient,
                    RuleIndex = d.Rule != null ? indexByRule[d.Rule] : null,
                    RuleName = d.Rule?.Name,
                    Action = d.Rule?.Action.ToString() ?? "NO_MATCH",
                    Targets = d.Targets,
                    Server = d.IsAllowed ? d.Server?.ToString() : null,
                })
                .ToList();

            return new RelayRulesResult
            {
                Outcome = RelayRulesOutcome.Succeeded,
                Test = new RelayRuleTestView
                {
                    Mode = mode == RelayMode.Automatic ? "AUTOMATIC" : "MANUAL",
                    RelayEnabled = relayOptions?.CurrentValue?.IsExternalDeliveryAllowed == true,
                    Facts = new RelayRuleTestFacts
                    {
                        SenderAddresses = facts.SenderAddresses.ToList(),
                        SenderDomains = facts.SenderDomains.ToList(),
                        ClientIp = facts.ClientIp != null ? AclAddressNormalizer.NormalizeIp(new System.Net.IPAddress(facts.ClientIp)) : null,
                        ClientName = facts.ClientName,
                        ReceivedHosts = facts.ReceivedHosts.ToList(),
                        ReceivedIps = facts.ReceivedIps.Select(b => AclAddressNormalizer.NormalizeIp(new System.Net.IPAddress(b))).ToList(),
                    },
                    Decisions = decisions,
                },
            };
        }

        /// <summary>ADR-057: odwołania <c>$grupa</c> w wyrażeniach muszą wskazywać istniejące grupy właściwego rodzaju.</summary>
        private async Task ValidateGroupReferencesAsync(List<RelayRule> rules, string prefix, Dictionary<string, string[]> errors, CancellationToken cancellationToken)
        {
            var withRefs = rules.Select((r, i) => (Rule: r, Index: i))
                .Where(x => x.Rule.ConditionExpression != null && x.Rule.ConditionExpression.Contains('$')).ToList();
            if (withRefs.Count == 0)
            {
                return;
            }

            var kinds = await dbContext.AclObjectGroups.AsNoTracking()
                .ToDictionaryAsync(g => g.NormalizedName, g => g.Kind, StringComparer.Ordinal, cancellationToken);
            foreach (var (rule, index) in withRefs)
            {
                var problems = RelayExpression.FindProblems(RelayExpression.Parse(rule.ConditionExpression).Root, kinds);
                if (problems.Count > 0)
                {
                    errors[$"{prefix}[{index}].expression"] = problems.ToArray();
                }
            }
        }

        private static RelayMessageFacts BuildFacts(RelayRuleTestInput input, Dictionary<string, string[]> errors)
        {
            RelayMessageFacts composed = RelayMessageFacts.ForComposedMessage(input.Sender);
            if (!string.IsNullOrWhiteSpace(input.Sender) && composed.SenderDomains.Count == 0)
            {
                errors["sender"] = new[] { "The sender must be an email address." };
            }

            byte[] clientIp = null;
            if (!string.IsNullOrWhiteSpace(input.ClientIp))
            {
                clientIp = AclAddressNormalizer.IpToBytes(AclAddressNormalizer.ParseIp(input.ClientIp));
                if (clientIp == null)
                {
                    errors["clientIp"] = new[] { "The server IP address must be an IPv4 or IPv6 address." };
                }
            }

            string clientName = null;
            if (!string.IsNullOrWhiteSpace(input.ClientName))
            {
                clientName = RelayMessageFacts.NormalizeHost(input.ClientName);
                if (clientName == null)
                {
                    errors["clientName"] = new[] { "The server name must be a domain name." };
                }
            }

            IReadOnlyCollection<string> hosts = Array.Empty<string>();
            IReadOnlyCollection<byte[]> ips = Array.Empty<byte[]>();
            if (!string.IsNullOrWhiteSpace(input.ReceivedHeaders))
            {
                string text = input.ReceivedHeaders.Replace("\r\n", "\n").Replace("\n", "\r\n").TrimEnd() + "\r\n\r\n";
                if (!text.TrimStart().StartsWith("Received:", StringComparison.OrdinalIgnoreCase))
                {
                    text = "Received: " + text.TrimStart();
                }

                RelayMessageFacts.ParseReceived(Encoding.UTF8.GetBytes(text), out hosts, out ips);
            }

            return new RelayMessageFacts
            {
                SenderAddresses = composed.SenderAddresses,
                SenderDomains = composed.SenderDomains,
                ClientIp = clientIp,
                ClientName = clientName,
                ReceivedHosts = hosts,
                ReceivedIps = ips,
            };
        }

        /// <summary>Walidacja i budowa encji z wejścia; kolejność listy = <see cref="RelayRule.SortOrder"/>.</summary>
        internal static List<RelayRule> Parse(List<RelayRuleInput> rules, string prefix, Dictionary<string, string[]> errors)
        {
            var result = new List<RelayRule>();
            if (rules == null)
            {
                errors[prefix] = new[] { "The rule list is required (an empty list = no rules, nothing goes out)." };
                return result;
            }

            if (rules.Count > MaxRules)
            {
                errors[prefix] = new[] { $"At most {MaxRules} rules." };
                return result;
            }

            DateTime now = DateTime.UtcNow;
            for (int i = 0; i < rules.Count; i++)
            {
                string path = $"{prefix}[{i}]";
                RelayRuleInput input = rules[i];
                if (input == null)
                {
                    errors[path] = new[] { "A rule cannot be empty." };
                    continue;
                }

                string name = input.Name?.Trim();
                if (string.IsNullOrEmpty(name))
                {
                    errors[path + ".name"] = new[] { "The rule name is required." };
                }
                else if (name.Length > RelayRuleModelConfiguration.NameMaxLength || name.Any(char.IsControl))
                {
                    errors[path + ".name"] = new[] { $"Name: at most {RelayRuleModelConfiguration.NameMaxLength} characters, no control characters." };
                }

                RelayRuleAction action = RelayRuleAction.FORWARD;
                if (!string.IsNullOrWhiteSpace(input.Action) &&
                    (!Enum.TryParse(input.Action.Trim(), true, out action) || !Enum.IsDefined(action) || int.TryParse(input.Action, out _)))
                {
                    errors[path + ".action"] = new[] { "The action must be FORWARD, REDIRECT or BLOCK." };
                }

                RelayRuleScope scope = RelayRuleScope.AUTOMATIC;
                if (!string.IsNullOrWhiteSpace(input.Scope) &&
                    (!Enum.TryParse(input.Scope.Trim(), true, out scope) || !Enum.IsDefined(scope) || int.TryParse(input.Scope, out _)))
                {
                    errors[path + ".scope"] = new[] { "The scope must be AUTOMATIC, MANUAL or BOTH." };
                }

                var redirect = new List<string>();
                var redirectInput = (input.RedirectTo ?? new List<string>()).Where(a => !string.IsNullOrWhiteSpace(a)).ToList();
                if (action == RelayRuleAction.REDIRECT)
                {
                    if (redirectInput.Count == 0 || redirectInput.Count > MaxRedirectTargets)
                    {
                        errors[path + ".redirectTo"] = new[] { $"Redirect requires 1 to {MaxRedirectTargets} target addresses." };
                    }

                    for (int t = 0; t < redirectInput.Count; t++)
                    {
                        NormalizedAddress target = RelayRuleEngine.NormalizeRecipient(redirectInput[t]);
                        if (target?.Domain == null)
                        {
                            errors[$"{path}.redirectTo[{t}]"] = new[] { "The target address must be an email address with a domain." };
                        }
                        else if (!redirect.Contains(target.Address, StringComparer.Ordinal))
                        {
                            redirect.Add(target.Address);
                        }
                    }

                    if (string.Join(",", redirect).Length > RelayRuleModelConfiguration.RedirectToMaxLength)
                    {
                        errors[path + ".redirectTo"] = new[] { "The target address list is too long." };
                    }
                }
                else if (redirectInput.Count > 0)
                {
                    errors[path + ".redirectTo"] = new[] { "Target addresses are allowed only for the REDIRECT action." };
                }

                string targetHost = null;
                int? targetPort = null;
                string targetTls = null;
                string targetLogin = null;
                string targetPassword = null;
                string senderAddress = null;
                bool hasTargetInput = !string.IsNullOrWhiteSpace(input.TargetHost) || input.TargetPort.HasValue || !string.IsNullOrWhiteSpace(input.TargetTlsMode)
                    || !string.IsNullOrWhiteSpace(input.TargetLogin) || !string.IsNullOrEmpty(input.TargetPassword) || !string.IsNullOrWhiteSpace(input.SenderAddress);
                if (action == RelayRuleAction.BLOCK)
                {
                    if (hasTargetInput)
                    {
                        errors[path + ".targetHost"] = new[] { "A blocking rule has no target server." };
                    }
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(input.TargetHost))
                    {
                        errors[path + ".targetHost"] = new[] { "Provide the target server (IP or DNS name): the relay server is set in each rule." };
                    }
                    else if (!RelayRuleValueNormalizer.TryNormalizeTargetHost(input.TargetHost, out targetHost, out string hostError))
                    {
                        errors[path + ".targetHost"] = new[] { hostError };
                    }

                    targetPort = input.TargetPort ?? RelayRuleValueNormalizer.DefaultTargetPort;
                    if (targetPort < 1 || targetPort > 65535)
                    {
                        errors[path + ".targetPort"] = new[] { "The port must be in the range 1–65535." };
                    }

                    targetTls = nameof(MailKit.Security.SecureSocketOptions.Auto);
                    if (!string.IsNullOrWhiteSpace(input.TargetTlsMode))
                    {
                        if (int.TryParse(input.TargetTlsMode, out _)
                            || !Enum.TryParse(input.TargetTlsMode.Trim(), true, out MailKit.Security.SecureSocketOptions tls) || !Enum.IsDefined(tls))
                        {
                            errors[path + ".targetTlsMode"] = new[] { "The TLS mode must be None, Auto, SslOnConnect, StartTls or StartTlsWhenAvailable." };
                        }
                        else
                        {
                            targetTls = tls.ToString();
                        }
                    }

                    string login = input.TargetLogin?.Trim();
                    if (!string.IsNullOrEmpty(login))
                    {
                        if (login.Length > RelayRuleModelConfiguration.CredentialMaxLength || login.Any(char.IsControl))
                        {
                            errors[path + ".targetLogin"] = new[] { $"Login: at most {RelayRuleModelConfiguration.CredentialMaxLength} characters, no control characters." };
                        }
                        else
                        {
                            targetLogin = login;
                        }
                    }

                    if (!string.IsNullOrEmpty(input.TargetPassword))
                    {
                        if (input.TargetPassword.Length > RelayRuleModelConfiguration.CredentialMaxLength)
                        {
                            errors[path + ".targetPassword"] = new[] { $"Password: at most {RelayRuleModelConfiguration.CredentialMaxLength} characters." };
                        }
                        else if (targetLogin == null)
                        {
                            errors[path + ".targetPassword"] = new[] { "A password needs a login." };
                        }
                        else
                        {
                            targetPassword = input.TargetPassword;
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(input.SenderAddress))
                    {
                        NormalizedAddress sender = AclAddressNormalizer.Normalize(input.SenderAddress);
                        if (sender?.Domain == null || sender.Address.Length > 320)
                        {
                            errors[path + ".senderAddress"] = new[] { "The sender address must be an email address with a domain, or empty to keep the original sender." };
                        }
                        else
                        {
                            senderAddress = sender.Address;
                        }
                    }
                }

                var conditions = new List<RelayRuleCondition>();
                string conditionExpression = null;
                var conditionInputs = input.Conditions ?? new List<RelayRuleConditionInput>();
                if (!string.IsNullOrWhiteSpace(input.Expression))
                {
                    if (conditionInputs.Count > 0)
                    {
                        errors[path + ".expression"] = new[] { "Provide an expression or a list of conditions, not both." };
                    }
                    else
                    {
                        var (root, exprErrors) = RelayExpression.Parse(input.Expression);
                        if (exprErrors.Count > 0)
                        {
                            errors[path + ".expression"] = exprErrors.Select(e => $"{e.Message} (at character {e.Position})").ToArray();
                        }
                        else
                        {
                            conditionExpression = ExpressionCore.Format(root);
                        }
                    }
                }
                else if (conditionInputs.Count == 0)
                {
                    errors[path + ".conditions"] = new[] { "A rule must have at least one condition (a rule without conditions would match nothing)." };
                }
                else if (conditionInputs.Count > MaxConditionsPerRule)
                {
                    errors[path + ".conditions"] = new[] { $"At most {MaxConditionsPerRule} conditions per rule." };
                }

                for (int c = 0; c < conditionInputs.Count && c < MaxConditionsPerRule; c++)
                {
                    string cpath = $"{path}.conditions[{c}]";
                    RelayRuleConditionInput ci = conditionInputs[c];
                    if (ci == null || string.IsNullOrWhiteSpace(ci.Type) || int.TryParse(ci.Type, out _)
                        || !Enum.TryParse(ci.Type.Trim(), true, out RelayRuleConditionType type) || !Enum.IsDefined(type))
                    {
                        errors[cpath + ".type"] = new[] { "Unknown condition type. Allowed: " + string.Join(", ", ConditionTypeNames) + "." };
                        continue;
                    }

                    if (!RelayRuleValueNormalizer.TryNormalize(type, ci.Value, out string value, out string error))
                    {
                        errors[cpath + ".value"] = new[] { error };
                        continue;
                    }

                    if (!conditions.Any(x => x.Type == type && x.Value == value))
                    {
                        conditions.Add(new RelayRuleCondition { Type = type, Value = value });
                    }
                }

                result.Add(new RelayRule
                {
                    Name = name,
                    IsEnabled = input.IsEnabled ?? true,
                    SortOrder = i,
                    Action = action,
                    Scope = scope,
                    RedirectTo = action == RelayRuleAction.REDIRECT ? string.Join(",", redirect) : null,
                    TargetHost = targetHost,
                    TargetPort = targetHost != null ? targetPort : null,
                    TargetTlsMode = targetHost != null ? targetTls : null,
                    TargetLogin = targetLogin,
                    TargetPassword = targetPassword,
                    SenderAddress = senderAddress,
                    CreatedAt = now,
                    Conditions = conditions,
                    ConditionExpression = conditionExpression,
                });
            }

            return result;
        }

        private Task<List<RelayRule>> LoadAsync(CancellationToken cancellationToken) =>
            dbContext.RelayRules.AsNoTracking().Include(r => r.Conditions)
                .OrderBy(r => r.SortOrder).ThenBy(r => r.Id)
                .ToListAsync(cancellationToken);

        private RelayRulesView ToView(List<RelayRule> rules)
        {
            RelayOptions options = relayOptions?.CurrentValue ?? new RelayOptions();
            var warnings = ComputeWarnings(rules);
            return new RelayRulesView
            {
                Version = ComputeVersion(rules),
                RelayEnabled = options.Enabled,
                ExternalDeliveryAllowed = options.IsExternalDeliveryAllowed,
                LegacyAutoRelaySettingsIgnored = options.AutomaticEmails.Any(e => !string.IsNullOrWhiteSpace(e))
                    || !string.IsNullOrWhiteSpace(options.AutomaticRelayExpression),
                Rules = rules.OrderBy(r => r.SortOrder).ThenBy(r => r.Id).Select(r => new RelayRuleView
                {
                    Id = r.Id,
                    Name = r.Name,
                    IsEnabled = r.IsEnabled,
                    Action = r.Action.ToString(),
                    Scope = r.Scope.ToString(),
                    RedirectTo = RelayRuleSnapshot.SplitAddresses(r.RedirectTo),
                    TargetHost = r.TargetHost,
                    TargetPort = r.TargetPort,
                    TargetTlsMode = r.TargetTlsMode,
                    TargetLogin = r.TargetLogin,
                    HasTargetPassword = !string.IsNullOrEmpty(r.TargetPassword),
                    SenderAddress = r.SenderAddress,
                    Conditions = r.Conditions.OrderBy(c => c.Id).Select(c => new RelayRuleConditionView
                    {
                        Type = c.Type.ToString(),
                        Value = c.Value,
                    }).ToList(),
                    Expression = ExpressionText(r),
                    Warnings = warnings.TryGetValue(r.Id, out var w) ? w : Array.Empty<string>(),
                }).ToList(),
            };
        }

        /// <summary>Kanoniczny tekst warunków reguły (zapisane wyrażenie albo równoważne dawnym warunkom).</summary>
        internal static string ExpressionText(RelayRule r) =>
            !string.IsNullOrWhiteSpace(r.ConditionExpression) ? r.ConditionExpression
            : RelayExpression.FromConditions(r.Conditions.OrderBy(c => c.Id)) is { } node ? ExpressionCore.Format(node) : string.Empty;

        /// <summary>
        /// Ostrzeżenia o zasłanianiu: włączona reguła o tych samych warunkach i zakresie co wcześniejsza włączona
        /// nigdy nie zadziała (wygrywa pierwsza pasująca); inna akcja = sprzeczność.
        /// </summary>
        internal static Dictionary<long, IReadOnlyList<string>> ComputeWarnings(IEnumerable<RelayRule> rules)
        {
            var result = new Dictionary<long, IReadOnlyList<string>>();
            var seen = new Dictionary<(string Expr, RelayRuleScope Scope), RelayRule>();
            foreach (RelayRule r in rules.Where(r => r.IsEnabled).OrderBy(r => r.SortOrder).ThenBy(r => r.Id))
            {
                var key = (ExpressionText(r), r.Scope);
                if (seen.TryGetValue(key, out RelayRule earlier))
                {
                    string kind = earlier.Action == r.Action ? "duplicates" : "conflicts with";
                    result[r.Id] = new[] { $"This rule never applies: it {kind} the earlier rule '{earlier.Name}' (same conditions and scope; the first matching rule wins)." };
                }
                else
                {
                    seen[key] = r;
                }
            }

            return result;
        }

        /// <summary>Opis reguł do audytu (bez sekretów: adresy, domeny, IP i nazwy serwerów).</summary>
        private static List<string> Describe(IEnumerable<RelayRule> rules) =>
            rules.OrderBy(r => r.SortOrder).ThenBy(r => r.Id).Select(r =>
                    $"#{r.SortOrder + 1} {r.Name}: {r.Action}/{r.Scope}"
                    + (r.Action == RelayRuleAction.REDIRECT ? $" -> {r.RedirectTo}" : string.Empty)
                    + (r.TargetHost != null ? $" via {r.TargetHost}:{r.TargetPort} ({r.TargetTlsMode})" : string.Empty)
                    + (string.IsNullOrEmpty(r.TargetLogin) ? string.Empty : $" login {r.TargetLogin}")
                    + (string.IsNullOrEmpty(r.SenderAddress) ? string.Empty : $" sender {r.SenderAddress}")
                    + " if " + (r.ConditionExpression ?? string.Join(" AND ", r.Conditions.OrderBy(c => c.Type).ThenBy(c => c.Value, StringComparer.Ordinal)
                        .Select(c => $"{c.Type}={c.Value}")))
                    + (r.IsEnabled ? string.Empty : " [disabled]"))
                .ToList();

        /// <summary>Skrót SHA-256 z kanonicznego opisu listy (z ID, więc zmienia się po każdym zapisie).</summary>
        internal static string ComputeVersion(IEnumerable<RelayRule> rules)
        {
            var text = new StringBuilder();
            foreach (RelayRule r in rules.OrderBy(r => r.SortOrder).ThenBy(r => r.Id))
            {
                text.Append(r.Id.ToString(CultureInfo.InvariantCulture)).Append('|').Append(r.SortOrder).Append('|')
                    .Append(r.IsEnabled ? '1' : '0').Append('|').Append(r.Action).Append('|').Append(r.Scope).Append('|')
                    .Append(r.Name).Append('|').Append(r.RedirectTo).Append('|').Append(r.TargetHost).Append('|')
                    .Append(r.TargetPort?.ToString(CultureInfo.InvariantCulture)).Append('|').Append(r.TargetTlsMode)
                    .Append('|').Append(r.TargetLogin).Append('|').Append(r.SenderAddress)
                    .Append('|').Append(string.IsNullOrEmpty(r.TargetPassword) ? "" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(r.TargetPassword)), 0, 4))
                    .Append('|').Append(r.ConditionExpression).Append('\n');
                foreach (RelayRuleCondition c in r.Conditions.OrderBy(c => c.Id))
                {
                    text.Append(' ').Append(c.Type).Append('=').Append(c.Value).Append('\n');
                }
            }

            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()));
            return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
        }
    }
}
