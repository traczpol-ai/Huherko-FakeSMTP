using System;
using System.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Huherko.FakeSmtp.Server;
using Microsoft.Extensions.Options;
using System.Text.Json;
using MailKit.Security;
using Microsoft.Extensions.Hosting;
using Huherko.FakeSmtp.Service;
using System.Text.Json.Serialization;
using NSwag.Annotations;
using System.ComponentModel;
using Huherko.FakeSmtp.Server.Settings;
using System.Collections.Generic;
using System.Runtime.ConstrainedExecution;
using Namotion.Reflection;
using Microsoft.EntityFrameworkCore.Metadata.Internal;
using DeepEqual.Syntax;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration;
using CommandLiners;
using System.Text.Json.Nodes;
using System.Dynamic;
using Microsoft.EntityFrameworkCore;

namespace Huherko.FakeSmtp.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class ServerController : Controller
    {
        private readonly Huherko.FakeSmtp.Server.Relay.IRelayRuleProvider relayRuleProvider;

        public ServerController(IFakeSmtpServer server, ImapServer imapServer, Huherko.FakeSmtp.Server.Pop3.Pop3Server pop3Server, IOptionsMonitor<ServerOptions> serverOptions,
            IOptionsMonitor<RelayOptions> relayOptions, IOptionsMonitor<DesktopOptions> desktopOptions, MapOptions<CommandLineOptions> commandLineOptions, CommandLineOptions cmdLineOptions, IHostingEnvironmentHelper hostingEnvironmentHelper,
            Huherko.FakeSmtp.Server.Listeners.ListenerManager listenerManager = null, Huherko.FakeSmtp.Server.Audit.IAuditLog audit = null,
            Huherko.FakeSmtp.Server.Relay.IRelayRuleProvider relayRuleProvider = null)
        {
            this.relayRuleProvider = relayRuleProvider;
            this.audit = audit ?? Huherko.FakeSmtp.Server.Audit.NullAuditLog.Instance;
            this.listenerManager = listenerManager;
            this.server = server;
            this.imapServer = imapServer;
            this.pop3Server = pop3Server;
            this.serverOptions = serverOptions;
            this.relayOptions = relayOptions;
            this.desktopOptions = desktopOptions;
            this.hostingEnvironmentHelper = hostingEnvironmentHelper;
            this.cmdLineOptions = cmdLineOptions;
            this.commandLineOptions = commandLineOptions;
        }

        private readonly IFakeSmtpServer server;
        private readonly Huherko.FakeSmtp.Server.Audit.IAuditLog audit;
        private readonly Huherko.FakeSmtp.Server.Listeners.ListenerManager listenerManager;
        private readonly ImapServer imapServer;
        private readonly Huherko.FakeSmtp.Server.Pop3.Pop3Server pop3Server;
        private readonly IOptionsMonitor<ServerOptions> serverOptions;
        private readonly IOptionsMonitor<RelayOptions> relayOptions;
        private readonly IOptionsMonitor<DesktopOptions> desktopOptions;
        private readonly IHostingEnvironmentHelper hostingEnvironmentHelper;
        private readonly CommandLineOptions cmdLineOptions;
        private readonly MapOptions<CommandLineOptions> commandLineOptions;

        /// <summary>
        /// Gets the current state and settings for the Huherko FakeSMTP server.
        /// </summary>
        /// <returns></returns>
        [HttpGet]
        public ApiModel.Server GetServer()
        {
            ApiModel.Server result = BuildServer();

            // Etap 4 (ADR-020): sekrety nigdy nie wychodzą z API, także do administratora.
            result.Users = result.Users?.Select(u => u with { Password = null }).ToArray();

            if (!IsAdministrator)
            {
                // Zwykły użytkownik nie konfiguruje serwera: bez listy kont SMTP/IMAP, relay i skryptów walidacji.
                result.Users = Array.Empty<UserOptions>();
                result.RelayAutomaticEmails = Array.Empty<string>();
                result.RelayAutomaticRelayExpression = null;
                result.CredentialsValidationExpression = null;
                result.RecipientValidationExpression = null;
                result.MessageValidationExpression = null;
                result.CommandValidationExpression = null;
                result.SettingsAreEditable = false;
                result.FileLogDirectory = null;
            }

            return result;
        }

        private bool IsAdministrator => User?.IsInRole(DbModel.Role.AdministratorName) == true;

        /// <summary>
        /// Uzupełnia hasła, których klient nie przesłał (GET ich nie zwraca): puste hasło konta SMTP/IMAP
        /// oznacza „bez zmian” dla istniejącego loginu; Zwraca błąd dla nowego konta bez hasła.
        /// </summary>
        public static string MergeSecrets(ApiModel.Server serverUpdate, ServerOptions currentServer, RelayOptions currentRelay)
        {
            if (serverUpdate.Users != null)
            {
                var merged = new List<UserOptions>();
                foreach (UserOptions user in serverUpdate.Users)
                {
                    if (user == null)
                    {
                        continue;
                    }

                    if (string.IsNullOrEmpty(user.Password))
                    {
                        string existing = currentServer?.Users?.FirstOrDefault(u =>
                            string.Equals(u.Username, user.Username, StringComparison.OrdinalIgnoreCase))?.Password;
                        if (string.IsNullOrEmpty(existing))
                        {
                            return $"Password is required for new user '{user.Username}'.";
                        }

                        merged.Add(user with { Password = existing });
                    }
                    else
                    {
                        merged.Add(user);
                    }
                }

                serverUpdate.Users = merged.ToArray();
            }

            return null;
        }

        private ApiModel.Server BuildServer()
        {
            string currentUserName = this.User?.Identity?.Name;
            string currentUserDefaultMailbox = MailboxOptions.DEFAULTNAME;

            if (!string.IsNullOrEmpty(currentUserName))
            {
                // ADR-079: domyślna skrzynka konta z bazy ma pierwszeństwo przed przestarzałą listą ServerOptions.Users.
                var accountDb = HttpContext?.RequestServices?.GetService(typeof(Huherko.FakeSmtp.Data.FakeSmtpDbContext)) as Huherko.FakeSmtp.Data.FakeSmtpDbContext;
                string normalizedName = Huherko.FakeSmtp.DbModel.AppUser.NormalizeUserName(currentUserName);
                var account = accountDb?.AppUsers.AsNoTracking()
                    .Where(u => u.NormalizedUserName == normalizedName)
                    .Select(u => new { u.DefaultMailbox })
                    .FirstOrDefault();
                var user = account != null ? null : serverOptions.CurrentValue.Users.FirstOrDefault(u => currentUserName.Equals(u.Username, StringComparison.CurrentCultureIgnoreCase));
                if (account != null)
                {
                    currentUserDefaultMailbox = string.IsNullOrWhiteSpace(account.DefaultMailbox) ? MailboxOptions.DEFAULTNAME : account.DefaultMailbox;
                }
                else if (user != null)
                {
                    currentUserDefaultMailbox = user.DefaultMailbox ?? MailboxOptions.DEFAULTNAME;
                }
            }

            var lockedSettings = GetLockedSettings(true);

            var serverOptionsCurrentValue = serverOptions.CurrentValue;
            var relayOptionsCurrentValue = relayOptions.CurrentValue;
            return new ApiModel.Server()
            {
                IsRunning = server.IsRunning,
                LockedSettings = lockedSettings,
                Port = serverOptionsCurrentValue.Port,
                ImapPort = serverOptionsCurrentValue.ImapPort,
                Pop3Port = serverOptionsCurrentValue.Pop3Port,
                ImapTlsMode = serverOptionsCurrentValue.ImapTlsMode.ToString(),
                Pop3TlsMode = serverOptionsCurrentValue.Pop3TlsMode.ToString(),
                Pop3SecureConnectionRequired = serverOptionsCurrentValue.Pop3SecureConnectionRequired,
                ImapSecureConnectionRequired = serverOptionsCurrentValue.ImapSecureConnectionRequired,
                HostName = serverOptionsCurrentValue.HostName,
                AllowRemoteConnections = serverOptionsCurrentValue.AllowRemoteConnections,
                BindAddress = serverOptionsCurrentValue.BindAddress,
                NumberOfMessagesToKeep = serverOptionsCurrentValue.NumberOfMessagesToKeep,
                NumberOfSessionsToKeep = serverOptionsCurrentValue.NumberOfSessionsToKeep,
                Exception = server.Exception?.Message,
                RelayEnabled = relayOptionsCurrentValue.Enabled,
                RelayExternalDeliveryAllowed = relayOptionsCurrentValue.IsExternalDeliveryAllowed,
                MaxMessageSize = serverOptionsCurrentValue.MaxMessageSize,
                MessageRetentionDays = serverOptionsCurrentValue.MessageRetentionDays,
                MessageRetentionMaxStorageMb = serverOptionsCurrentValue.MessageRetentionMaxStorageMb,
                MessageRetentionOverflowAction = serverOptionsCurrentValue.MessageRetentionOverflowAction.ToString(),
                AuditRetentionDays = serverOptionsCurrentValue.AuditRetentionDays,
                FileLogEnabled = serverOptionsCurrentValue.FileLogEnabled,
                FileLogFormat = serverOptionsCurrentValue.FileLogFormat.ToString(),
                FileLogDirectory = Huherko.FakeSmtp.Server.FileLog.FileLogSettings.Directory(serverOptionsCurrentValue),
                FileLogRetentionDays = Huherko.FakeSmtp.Server.FileLog.FileLogSettings.Days(serverOptionsCurrentValue),
                FileLogMaxFileSizeMb = (int)(Huherko.FakeSmtp.Server.FileLog.FileLogSettings.FileBytes(serverOptionsCurrentValue) / 1024 / 1024),
                FileLogMaxTotalSizeMb = (int)(Huherko.FakeSmtp.Server.FileLog.FileLogSettings.TotalBytes(serverOptionsCurrentValue) / 1024 / 1024),
                RelayAutomaticEmails = relayOptionsCurrentValue.AutomaticEmails.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray(),
                RelayAutomaticRelayExpression = relayOptionsCurrentValue.AutomaticRelayExpression,
                SettingsAreEditable = hostingEnvironmentHelper.SettingsAreEditable,
                DisableMessageSanitisation = serverOptionsCurrentValue.DisableMessageSanitisation,
                TlsMode = serverOptionsCurrentValue.TlsMode.ToString(),
                AuthenticationRequired = serverOptionsCurrentValue.AuthenticationRequired,
                SmtpAllowAnyCredentials = serverOptionsCurrentValue.SmtpAllowAnyCredentials,
                SecureConnectionRequired = serverOptionsCurrentValue.SecureConnectionRequired,
                CredentialsValidationExpression = serverOptionsCurrentValue.CredentialsValidationExpression,
                RecipientValidationExpression = serverOptionsCurrentValue.RecipientValidationExpression,
                MessageValidationExpression = serverOptionsCurrentValue.MessageValidationExpression,
                CommandValidationExpression = serverOptionsCurrentValue.CommandValidationExpression,
                DisableIPv6 = serverOptionsCurrentValue.DisableIPv6,
                WebAuthenticationRequired = serverOptionsCurrentValue.WebAuthenticationRequired,
                // Opcja [Obsolete] w upstream, ale nadal obsługiwana i edytowalna w ustawieniach.
#pragma warning disable CS0618
                DeliverMessagesToUsersDefaultMailbox = serverOptionsCurrentValue.DeliverMessagesToUsersDefaultMailbox,
#pragma warning restore CS0618
                Users = serverOptionsCurrentValue.Users,
                Mailboxes = serverOptionsCurrentValue.Mailboxes,
                DesktopMinimiseToTrayIcon = desktopOptions.CurrentValue.MinimiseToTrayIcon,
                IsDesktopApp = cmdLineOptions.IsDesktopApp,
                SmtpEnabledAuthTypesWhenNotSecureConnection = serverOptionsCurrentValue.SmtpEnabledAuthTypesWhenNotSecureConnection.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
                SmtpEnabledAuthTypesWhenSecureConnection = serverOptionsCurrentValue.SmtpEnabledAuthTypesWhenSecureConnection.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
                CurrentUserName = currentUserName,
                CurrentUserDefaultMailboxName = currentUserDefaultMailbox,
                HtmlValidateConfig = serverOptionsCurrentValue.HtmlValidateConfig != null ? serverOptionsCurrentValue.HtmlValidateConfig : null,
                DisableHtmlValidation = serverOptionsCurrentValue.DisableHtmlValidation,
                DisableHtmlCompatibilityCheck = serverOptionsCurrentValue.DisableHtmlCompatibilityCheck,
                OAuth2Authority = serverOptionsCurrentValue.OAuth2Authority,
                OAuth2Audience = serverOptionsCurrentValue.OAuth2Audience,
                OAuth2Issuer = serverOptionsCurrentValue.OAuth2Issuer
            };
        }

        private IDictionary<string, string> GetLockedSettings(bool toJsonCasing)
        {
            Dictionary<string, string> lockedSettings = new Dictionary<string, string>();

            if (!hostingEnvironmentHelper.SettingsAreEditable)
            {
                var properties = typeof(ApiModel.Server).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                foreach (var property in properties)
                {
                    lockedSettings[property.Name] = "All settings are locked.";
                }

            }
            else
            {
                var fixedConfigSources = new ConfigurationBuilder().AddEnvironmentVariables()
                            .AddCommandLineOptions(commandLineOptions).Build();

                var fixedConfig = new SettingsFile
                {
                    ServerOptions = fixedConfigSources.GetSection("ServerOptions").Get<ServerOptionsSource>(),
                    DesktopOptions = fixedConfigSources.GetSection("DesktopOptions").Get<DesktopOptionsSource>(),
                    RelayOptions = fixedConfigSources.GetSection("RelayOptions").Get<RelayOptionsSource>()
                };

                if (fixedConfig.ServerOptions != null)
                {
                    foreach (var p in fixedConfig.ServerOptions.GetType().GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public))
                    {
                        if (p.GetValue(fixedConfig.ServerOptions) != null)
                        {
                            lockedSettings[p.Name] = "Specified using command line option or environment variable";
                        }
                    }
                }

                if (fixedConfig.RelayOptions != null)
                {
                    foreach (var p in fixedConfig.RelayOptions.GetType().GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public))
                    {
                        if (p.GetValue(fixedConfig.RelayOptions) != null)
                        {
                            lockedSettings["Relay" + p.Name] = "Specified using command line option or environment variable";
                        }
                    }
                }

                if (fixedConfig.DesktopOptions != null)
                {
                    foreach (var p in fixedConfig.DesktopOptions.GetType().GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public))
                    {
                        if (p.GetValue(fixedConfig.DesktopOptions) != null)
                        {
                            lockedSettings["Desktop" + p.Name] = "Specified using command line option or environment variable";
                        }
                    }
                }


                if (this.hostingEnvironmentHelper.IsRunningInContainer())
                {
                    lockedSettings[nameof(ApiModel.Server.Port)]= "Running in a container. Change this port mapping in the container host.";
                    lockedSettings[nameof(ApiModel.Server.ImapPort)]= "Running in a container. Change this port mapping in the container host.";
                    lockedSettings[nameof(ApiModel.Server.AllowRemoteConnections)]= "Running in a container. Change this port mapping in the container host.";
                }
            }

            if (toJsonCasing)
            {
                foreach (var lockedSetting in lockedSettings.ToArray())
                {
                    lockedSettings.Remove(lockedSetting.Key);
                    lockedSettings[ConvertPropertyNameToJsonCasing(lockedSetting.Key)] = lockedSetting.Value;
                }
            }

            return lockedSettings;
        }

        private static string ConvertPropertyNameToJsonCasing(string propertyName)
        {
            return string.Join('.', propertyName.Split('.').Select(p => p[..1].ToLower() + p[1..]));
        }

        /// <summary>
        /// S11-014: the first problem with values that cannot be saved, or <c>null</c>. Settings that the request left out were filled
        /// in before (S11-024), so an empty value here was sent on purpose and is refused.
        /// </summary>
        private static string FindInvalidValue(ApiModel.Server update)
        {
            foreach (var (name, value) in new[] { ("tlsMode", update.TlsMode), ("imapTlsMode", update.ImapTlsMode), ("pop3TlsMode", update.Pop3TlsMode) })
            {
                // No IMAP TLS mode means the default one (clients older than this field).
                if (string.IsNullOrWhiteSpace(value) ? name != "imapTlsMode" : !Enum.GetNames<TlsMode>().Contains(value, StringComparer.Ordinal))
                {
                    return $"{name} must be one of: {string.Join(", ", Enum.GetNames<TlsMode>())}.";
                }
            }

            if (update.SmtpEnabledAuthTypesWhenNotSecureConnection == null || update.SmtpEnabledAuthTypesWhenSecureConnection == null)
            {
                return "smtpEnabledAuthTypesWhenNotSecureConnection and smtpEnabledAuthTypesWhenSecureConnection are required.";
            }

            return update.RelayAutomaticEmails == null ? "relayAutomaticEmails is required." : null;
        }

        /// <summary>
        /// S11-024: a setting that the request does not mention keeps its value. A missing number or switch used to count as 0 or
        /// false, so a script that sent only the setting it wanted to change reset the others and stopped the listeners.
        /// <c>supplied</c> holds the names in the request; <c>null</c> = the settings did not come from a request.
        /// </summary>
        private static void KeepOmittedSettings(ApiModel.Server update, ApiModel.Server current, ISet<string> supplied)
        {
            if (supplied == null)
            {
                return;
            }

            foreach (var property in typeof(ApiModel.Server).GetProperties().Where(p => p.SetMethod?.IsPublic == true && !supplied.Contains(p.Name)))
            {
                property.SetValue(update, property.GetValue(current));
            }
        }

        /// <summary>
        /// Updates the state of and settings for the Huherko FakeSMTP server. Settings that the request does not contain stay as they are.
        /// </summary>
        /// Settings can not be updated if disabled in Huherko FakeSMTP settings or if the settings file is not writable.
        /// <param name="serverUpdate"></param>
        [HttpPost]
        [SuppliedSettingsFilter]
        [Microsoft.AspNetCore.Authorization.Authorize(Policy = Huherko.FakeSmtp.Server.Identity.AppAuth.AdminOnlyPolicy)] // etap 4
        [SwaggerResponse(System.Net.HttpStatusCode.OK, typeof(void), Description = "If settings were successfully updated and state changes initiated (not not applied synchronously and can fail).")]
        [SwaggerResponse(System.Net.HttpStatusCode.Forbidden, typeof(void), Description = "If settings are not editable")]
        public ActionResult UpdateServer(ApiModel.Server serverUpdate)
        {

            if (!hostingEnvironmentHelper.SettingsAreEditable)
            {
                return Unauthorized("Settings are locked");
            }

            var currentSettings = GetServer();
            if (!SuppliedSettingsFilter.TryGetSupplied(HttpContext, out ISet<string> supplied))
            {
                return BadRequest("The request body must be a JSON object.");
            }

            KeepOmittedSettings(serverUpdate, currentSettings, supplied);

            var lockedSettings = GetLockedSettings(false);
            if (lockedSettings.Any())
            {
                foreach (var lockedSetting in lockedSettings)
                {
                    var oldValue = currentSettings.TryGetPropertyValue<object>(lockedSetting.Key);
                    var newValue = serverUpdate.TryGetPropertyValue<object>(lockedSetting.Key);

                    if (!oldValue.IsDeepEqual(newValue))
                    {
                        return Unauthorized($"The property '{ConvertPropertyNameToJsonCasing(lockedSetting.Key)}' is locked because '{lockedSetting.Value}'");

                    }
                }
            }

            if (FindInvalidValue(serverUpdate) is string invalidValue) // S11-014: used to end with status 500
            {
                return BadRequest(invalidValue);
            }

            // Etap 14 (ADR-034): brak pola retencji w żądaniu = bez zmian (starszy klient nie zmienia retencji).
            serverUpdate.MessageRetentionDays ??= serverOptions.CurrentValue.MessageRetentionDays;
            serverUpdate.MessageRetentionMaxStorageMb ??= serverOptions.CurrentValue.MessageRetentionMaxStorageMb;
            serverUpdate.MessageRetentionOverflowAction ??= serverOptions.CurrentValue.MessageRetentionOverflowAction.ToString();
            serverUpdate.AuditRetentionDays ??= serverOptions.CurrentValue.AuditRetentionDays;
            string retentionError = Huherko.FakeSmtp.Server.Retention.RetentionSettings.Validate(serverUpdate);
            if (retentionError != null)
            {
                return BadRequest(retentionError);
            }

            // ADR-093: like the retention, a missing field changes nothing.
            serverUpdate.FileLogEnabled ??= currentSettings.FileLogEnabled;
            serverUpdate.FileLogFormat ??= currentSettings.FileLogFormat;
            serverUpdate.FileLogDirectory ??= currentSettings.FileLogDirectory;
            serverUpdate.FileLogRetentionDays ??= currentSettings.FileLogRetentionDays;
            serverUpdate.FileLogMaxFileSizeMb ??= currentSettings.FileLogMaxFileSizeMb;
            serverUpdate.FileLogMaxTotalSizeMb ??= currentSettings.FileLogMaxTotalSizeMb;
            if (serverUpdate.FileLogDirectory != currentSettings.FileLogDirectory)
            {
                return BadRequest("fileLogDirectory can be changed only in the settings file or on the command line.");
            }

            string fileLogError = Huherko.FakeSmtp.Server.FileLog.FileLogSettings.Validate(serverUpdate);
            if (fileLogError != null)
            {
                return BadRequest(fileLogError);
            }

            bool usersOmitted = supplied?.Contains(nameof(ApiModel.Server.Users)) == false;
            if (usersOmitted)
            {
                serverUpdate.Users = serverOptions.CurrentValue.Users; // with the passwords, which GetServer leaves out
            }

            string secretsError = usersOmitted ? null : MergeSecrets(serverUpdate, serverOptions.CurrentValue, relayOptions.CurrentValue);
            if (secretsError != null)
            {
                return BadRequest(secretsError);
            }

            // Etap 14 (ADR-033): stan sprzed zmiany bez maskowania sekretów, tylko do porównania (do audytu idą wyłącznie
            // nazwy zmienionych pól i wartości z białej listy SettingsAuditDiff).
            ApiModel.Server settingsBefore = BuildServer();

            // Etap 11a (ADR-030): porty/adres listenerów domyślnych nie mogą kolidować z dodatkowymi listenerami z bazy.
            if (listenerManager != null)
            {
                var proposed = serverOptions.CurrentValue with
                {
                    Port = serverUpdate.Port,
                    BindAddress = serverUpdate.BindAddress,
                    AllowRemoteConnections = serverUpdate.AllowRemoteConnections,
                    DisableIPv6 = serverUpdate.DisableIPv6,
                    ImapPort = serverUpdate.ImapPort,
                    Pop3Port = serverUpdate.Pop3Port,
                };
                var conflicts = listenerManager.CheckServerOptionsAsync(proposed).GetAwaiter().GetResult();
                if (conflicts.Count > 0)
                {
                    return BadRequest(string.Join(" ", conflicts));
                }
            }

            string saveError;
            lock (SettingsFileStore.SyncRoot)
            {
                saveError = SaveSettings(serverUpdate);
            }

            if (saveError != null)
            {
                return BadRequest(saveError);
            }

            RecordSettingsAudit(settingsBefore, serverUpdate, settingsBefore.RelayEnabled);

            if (supplied?.Contains(nameof(ApiModel.Server.IsRunning)) == false)
            {
                return Ok(); // the request says nothing about starting or stopping
            }

            if (!serverUpdate.IsRunning && this.server.IsRunning)
            {
                this.server.Stop();
            }
            else if (serverUpdate.IsRunning && !this.server.IsRunning)
            {
                this.server.TryStart();
            }

            if (!serverUpdate.IsRunning && this.imapServer.IsRunning)
            {
                this.imapServer.Stop();
            }
            else if (serverUpdate.IsRunning && !this.imapServer.IsRunning)
            {
                this.imapServer.TryStart();
            }


            if (!serverUpdate.IsRunning && this.pop3Server.IsRunning)
            {
                this.pop3Server.Stop();
            }
            else if (serverUpdate.IsRunning && !this.pop3Server.IsRunning)
            {
                this.pop3Server.TryStart();
            }

            return Ok();
        }

        /// <summary>Writes the settings that differ from the defaults and returns the reason when they are refused.</summary>
        private string SaveSettings(ApiModel.Server serverUpdate)
        {
            SettingsFile defaultSettingsFile = JsonSerializer.Deserialize(System.IO.File.ReadAllText(hostingEnvironmentHelper.GetDefaultSettingsFilePath()), SettingsFileSerializationContext.Default.SettingsFile);


            string editableSettingsFilePath = hostingEnvironmentHelper.GetEditableSettingsFilePath();

            SettingsFile newSettingsFile = new SettingsFile();
            if (editableSettingsFilePath != null && System.IO.File.Exists(editableSettingsFilePath))
            {
                newSettingsFile = JsonSerializer.Deserialize(System.IO.File.ReadAllText(hostingEnvironmentHelper.GetEditableSettingsFilePath()), SettingsFileSerializationContext.Default.SettingsFile);
            }

            ServerOptionsSource newSettings = newSettingsFile.ServerOptions = newSettingsFile.ServerOptions ?? new ServerOptionsSource();
            RelayOptionsSource newRelaySettings = newSettingsFile.RelayOptions ?? newSettingsFile.RelayOptions ?? new RelayOptionsSource();
            DesktopOptionsSource newDesktopSettings = newSettingsFile.DesktopOptions ?? newSettingsFile.DesktopOptions ?? new DesktopOptionsSource();

            //Horrible without reflection! Maybe source generators can do this?
            newSettings.Port = serverUpdate.Port != defaultSettingsFile.ServerOptions.Port ? serverUpdate.Port : null;
            newSettings.HostName = serverUpdate.HostName != defaultSettingsFile.ServerOptions.HostName ? serverUpdate.HostName : null;
            newSettings.AllowRemoteConnections = serverUpdate.AllowRemoteConnections != defaultSettingsFile.ServerOptions.AllowRemoteConnections ? serverUpdate.AllowRemoteConnections : null;
            newSettings.BindAddress = serverUpdate.BindAddress != defaultSettingsFile.ServerOptions.BindAddress ? serverUpdate.BindAddress : null;
            newSettings.NumberOfMessagesToKeep = serverUpdate.NumberOfMessagesToKeep != defaultSettingsFile.ServerOptions.NumberOfMessagesToKeep ? serverUpdate.NumberOfMessagesToKeep : null;
            newSettings.NumberOfSessionsToKeep = serverUpdate.NumberOfSessionsToKeep != defaultSettingsFile.ServerOptions.NumberOfSessionsToKeep ? serverUpdate.NumberOfSessionsToKeep : null;
            newSettings.ImapPort = serverUpdate.ImapPort != defaultSettingsFile.ServerOptions.ImapPort ? serverUpdate.ImapPort : null;
            newSettings.Pop3Port = serverUpdate.Pop3Port != defaultSettingsFile.ServerOptions.Pop3Port ? serverUpdate.Pop3Port : null;
            var imapTls = string.IsNullOrWhiteSpace(serverUpdate.ImapTlsMode) ? defaultSettingsFile.ServerOptions.ImapTlsMode : Enum.Parse<TlsMode>(serverUpdate.ImapTlsMode);
            newSettings.ImapTlsMode = imapTls != defaultSettingsFile.ServerOptions.ImapTlsMode ? imapTls : null;
            newSettings.Pop3TlsMode = Enum.Parse<TlsMode>(serverUpdate.Pop3TlsMode) != defaultSettingsFile.ServerOptions.Pop3TlsMode ? Enum.Parse<TlsMode>(serverUpdate.Pop3TlsMode) : null;
            newSettings.Pop3SecureConnectionRequired = serverUpdate.Pop3SecureConnectionRequired != defaultSettingsFile.ServerOptions.Pop3SecureConnectionRequired ? serverUpdate.Pop3SecureConnectionRequired : null;
            newSettings.ImapSecureConnectionRequired = serverUpdate.ImapSecureConnectionRequired != defaultSettingsFile.ServerOptions.ImapSecureConnectionRequired ? serverUpdate.ImapSecureConnectionRequired : null;
            newSettings.DisableMessageSanitisation = serverUpdate.DisableMessageSanitisation != defaultSettingsFile.ServerOptions.DisableMessageSanitisation ? serverUpdate.DisableMessageSanitisation : null;
            newSettings.TlsMode =  Enum.Parse<TlsMode>(serverUpdate.TlsMode) != defaultSettingsFile.ServerOptions.TlsMode ? Enum.Parse<TlsMode>(serverUpdate.TlsMode) : null;
            newSettings.AuthenticationRequired = serverUpdate.AuthenticationRequired != defaultSettingsFile.ServerOptions.AuthenticationRequired ? serverUpdate.AuthenticationRequired : null;
            newSettings.SecureConnectionRequired = serverUpdate.SecureConnectionRequired != defaultSettingsFile.ServerOptions.SecureConnectionRequired ? serverUpdate.SecureConnectionRequired : null;
            newSettings.CredentialsValidationExpression = serverUpdate.CredentialsValidationExpression != defaultSettingsFile.ServerOptions.CredentialsValidationExpression ? serverUpdate.CredentialsValidationExpression : null;
            newSettings.RecipientValidationExpression = serverUpdate.RecipientValidationExpression != defaultSettingsFile.ServerOptions.RecipientValidationExpression ? serverUpdate.RecipientValidationExpression : null;
            newSettings.CommandValidationExpression = serverUpdate.CommandValidationExpression != defaultSettingsFile.ServerOptions.CommandValidationExpression ? serverUpdate.CommandValidationExpression : null;
            newSettings.MessageValidationExpression = serverUpdate.MessageValidationExpression != defaultSettingsFile.ServerOptions.MessageValidationExpression ? serverUpdate.MessageValidationExpression : null;
            newSettings.DisableIPv6 = serverUpdate.DisableIPv6 != defaultSettingsFile.ServerOptions.DisableIPv6 ? serverUpdate.DisableIPv6 : null;
            newSettings.Users = serverUpdate.Users != defaultSettingsFile.ServerOptions.Users ? serverUpdate.Users : null;
            newSettings.Mailboxes = serverUpdate.Mailboxes != defaultSettingsFile.ServerOptions.Mailboxes ? serverUpdate.Mailboxes : null;
            newSettings.WebAuthenticationRequired = serverUpdate.WebAuthenticationRequired != defaultSettingsFile.ServerOptions.WebAuthenticationRequired ? serverUpdate.WebAuthenticationRequired : null;
            newSettings.DeliverMessagesToUsersDefaultMailbox = serverUpdate.DeliverMessagesToUsersDefaultMailbox != defaultSettingsFile.ServerOptions.DeliverMessagesToUsersDefaultMailbox ? serverUpdate.DeliverMessagesToUsersDefaultMailbox : null;
            newSettings.SmtpAllowAnyCredentials = serverUpdate.SmtpAllowAnyCredentials != defaultSettingsFile.ServerOptions.SmtpAllowAnyCredentials ? serverUpdate.SmtpAllowAnyCredentials : null;
            newSettings.SmtpEnabledAuthTypesWhenNotSecureConnection = string.Join(",", serverUpdate.SmtpEnabledAuthTypesWhenNotSecureConnection) != defaultSettingsFile.ServerOptions.SmtpEnabledAuthTypesWhenNotSecureConnection ? string.Join(",", serverUpdate.SmtpEnabledAuthTypesWhenNotSecureConnection) : null;
            newSettings.SmtpEnabledAuthTypesWhenSecureConnection = string.Join(",", serverUpdate.SmtpEnabledAuthTypesWhenSecureConnection) != defaultSettingsFile.ServerOptions.SmtpEnabledAuthTypesWhenSecureConnection ? string.Join(",", serverUpdate.SmtpEnabledAuthTypesWhenSecureConnection) : null;
            newSettings.HtmlValidateConfig = serverUpdate.HtmlValidateConfig != defaultSettingsFile.ServerOptions.HtmlValidateConfig ?  serverUpdate.HtmlValidateConfig : null;
            newSettings.DisableHtmlValidation = serverUpdate.DisableHtmlValidation != defaultSettingsFile.ServerOptions.DisableHtmlValidation ? serverUpdate.DisableHtmlValidation : null;
            newSettings.DisableHtmlCompatibilityCheck = serverUpdate.DisableHtmlCompatibilityCheck != defaultSettingsFile.ServerOptions.DisableHtmlCompatibilityCheck ? serverUpdate.DisableHtmlCompatibilityCheck : null;
            newSettings.OAuth2Authority = serverUpdate.OAuth2Authority != defaultSettingsFile.ServerOptions.OAuth2Authority ? serverUpdate.OAuth2Authority : null;
            newSettings.OAuth2Audience = serverUpdate.OAuth2Audience != defaultSettingsFile.ServerOptions.OAuth2Audience ? serverUpdate.OAuth2Audience : null;
            newSettings.OAuth2Issuer = serverUpdate.OAuth2Issuer != defaultSettingsFile.ServerOptions.OAuth2Issuer ? serverUpdate.OAuth2Issuer : null;

            if (serverUpdate.MaxMessageSize < 0)
            {
                return "Max message size cannot be negative. Use 0 for no limit.";
            }

            // Brak pola w żądaniu = bez zmian (starszy klient nie może po cichu zdjąć limitu); 0 = bez limitu.
            long? requestedMaxMessageSize = serverUpdate.MaxMessageSize ?? serverOptions.CurrentValue.MaxMessageSize;
            newSettings.MaxMessageSize = requestedMaxMessageSize != defaultSettingsFile.ServerOptions.MaxMessageSize ? (requestedMaxMessageSize ?? 0) : null;

            var defaults = defaultSettingsFile.ServerOptions;
            newSettings.MessageRetentionDays = serverUpdate.MessageRetentionDays != (defaults.MessageRetentionDays ?? 0) ? serverUpdate.MessageRetentionDays : null;
            newSettings.MessageRetentionMaxStorageMb = serverUpdate.MessageRetentionMaxStorageMb != (defaults.MessageRetentionMaxStorageMb ?? 0) ? serverUpdate.MessageRetentionMaxStorageMb : null;
            var overflow = Enum.Parse<RetentionOverflowAction>(serverUpdate.MessageRetentionOverflowAction, true);
            newSettings.MessageRetentionOverflowAction = overflow != (defaults.MessageRetentionOverflowAction ?? RetentionOverflowAction.WarnOnly) ? overflow : null;
            newSettings.AuditRetentionDays = serverUpdate.AuditRetentionDays != (defaults.AuditRetentionDays ?? 365) ? serverUpdate.AuditRetentionDays : null;

            newSettings.FileLogEnabled = serverUpdate.FileLogEnabled != (defaults.FileLogEnabled ?? false) ? serverUpdate.FileLogEnabled : null;
            var fileLogFormat = Enum.Parse<FileLogFormat>(serverUpdate.FileLogFormat);
            newSettings.FileLogFormat = fileLogFormat != (defaults.FileLogFormat ?? FileLogFormat.Json) ? fileLogFormat : null;
            newSettings.FileLogRetentionDays = serverUpdate.FileLogRetentionDays != (defaults.FileLogRetentionDays ?? 30) ? serverUpdate.FileLogRetentionDays : null;
            newSettings.FileLogMaxFileSizeMb = serverUpdate.FileLogMaxFileSizeMb != (defaults.FileLogMaxFileSizeMb ?? 50) ? serverUpdate.FileLogMaxFileSizeMb : null;
            newSettings.FileLogMaxTotalSizeMb = serverUpdate.FileLogMaxTotalSizeMb != (defaults.FileLogMaxTotalSizeMb ?? 1024) ? serverUpdate.FileLogMaxTotalSizeMb : null;

            // Etap 10b (ADR-012, ADR-028): zgoda na zewnętrzny relay zapisywana jak inne ustawienia; endpoint jest AdminOnly.
            bool previousRelayEnabled = relayOptions.CurrentValue.Enabled;
            newRelaySettings.Enabled = serverUpdate.RelayEnabled != (defaultSettingsFile.RelayOptions.Enabled ?? false) ? serverUpdate.RelayEnabled : null;
            if (previousRelayEnabled != serverUpdate.RelayEnabled)
            {
                Serilog.Log.Logger.ForContext<ServerController>().Warning(
                    "External relay and delivery {state} by administrator {adminUserId}.",
                    serverUpdate.RelayEnabled ? "ENABLED" : "disabled", Huherko.FakeSmtp.Server.Identity.AppAuth.GetUserId(User));
            }

            newRelaySettings.AutomaticEmails = serverUpdate.RelayAutomaticEmails.Where(s => !String.IsNullOrWhiteSpace(s)).ToArray() != defaultSettingsFile.RelayOptions.AutomaticEmails.Where(s => !String.IsNullOrWhiteSpace(s)).ToArray() ? serverUpdate.RelayAutomaticEmails.Where(s => !String.IsNullOrWhiteSpace(s)).ToArray() : null;
            newRelaySettings.AutomaticRelayExpression = serverUpdate.RelayAutomaticRelayExpression != defaultSettingsFile.RelayOptions.AutomaticRelayExpression ? serverUpdate.RelayAutomaticRelayExpression : null;

            newDesktopSettings.MinimiseToTrayIcon = serverUpdate.DesktopMinimiseToTrayIcon;

            string editableSettingsFileDir = System.IO.Path.GetDirectoryName(editableSettingsFilePath);
            if (!System.IO.Directory.Exists(editableSettingsFileDir))
            {
                System.IO.Directory.CreateDirectory(editableSettingsFileDir);
            }

            SettingsFileStore.Write(editableSettingsFilePath,
                JsonSerializer.Serialize(new SettingsFile
                {
                    ServerOptions = newSettings,
                    RelayOptions = newRelaySettings,
                    DesktopOptions = newDesktopSettings
                },
                    SettingsFileSerializationContext.Default.SettingsFile
            ));

            return null;
        }

        private void RecordSettingsAudit(ApiModel.Server before, ApiModel.Server after, bool previousRelayEnabled)
        {
            var diff = Huherko.FakeSmtp.Server.Audit.SettingsAuditDiff.Compute(before, after);
            if (diff.HasChanges)
            {
                var entry = new Huherko.FakeSmtp.Server.Audit.AuditEntry(Huherko.FakeSmtp.Server.Audit.AuditActions.SettingsUpdated)
                    .Target(Huherko.FakeSmtp.Server.Audit.AuditTargets.Settings, "server", "Server settings")
                    .With("changedFields", diff.ChangedFields)
                    .With("changes", diff.Changes);
                if (diff.AccountsAdded.Count > 0) entry.With("accountsAdded", diff.AccountsAdded);
                if (diff.AccountsRemoved.Count > 0) entry.With("accountsRemoved", diff.AccountsRemoved);
                // Konta, którym zmieniono hasło (sama nazwa konta, bez wartości).
                if (diff.AccountsWithNewSecret.Count > 0) entry.With("accountsUpdated", diff.AccountsWithNewSecret);
                audit.RecordAsync(entry).GetAwaiter().GetResult();
            }

            if (previousRelayEnabled != after.RelayEnabled)
            {
                audit.RecordAsync(new Huherko.FakeSmtp.Server.Audit.AuditEntry(Huherko.FakeSmtp.Server.Audit.AuditActions.RelayEnabledChanged)
                    .Target(Huherko.FakeSmtp.Server.Audit.AuditTargets.Settings, "relay", "External relay")
                    .With("enabled", after.RelayEnabled)).GetAwaiter().GetResult();
            }
        }
    }

    internal class SettingsFile
    {
        public ServerOptionsSource ServerOptions { get; set; }
        public RelayOptionsSource RelayOptions { get; set; }

        public DesktopOptionsSource DesktopOptions { get; set; }
    }

  
    [JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, ReadCommentHandling =JsonCommentHandling.Skip, UseStringEnumConverter = true)]
    [JsonSerializable(typeof(SettingsFile))]
    internal partial class SettingsFileSerializationContext : JsonSerializerContext
    {
    }
}