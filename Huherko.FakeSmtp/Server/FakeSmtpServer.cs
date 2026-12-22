using Microsoft.Extensions.Options;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Hubs;
using Rnwood.SmtpServer;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using MimeKit;
using MailKit.Net.Smtp;
using System.Reactive.Linq;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Jint;
using Jint.Native;
using Jint.Native.Json;
using Jint.Runtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Huherko.FakeSmtp.Data;
using Rnwood.SmtpServer.Extensions.Auth;
using Serilog;
using SmtpResponse = Rnwood.SmtpServer.SmtpResponse;
using Microsoft.Extensions.Hosting;
using System.Threading;
using Huherko.FakeSmtp.Server.Settings;
using DeepEqual.Syntax;
using MailboxOptions = Huherko.FakeSmtp.Server.Settings.MailboxOptions;
using DotNet.Globbing;
using System.Text.RegularExpressions;
using static System.Formats.Asn1.AsnWriter;
using static MailKit.Net.Imap.ImapMailboxFilter;
using Org.BouncyCastle.Cms;
using LinqKit;
using Org.BouncyCastle.Bcpg.OpenPgp;
using System.Security.Authentication;
using System.Net.Security;
using Huherko.FakeSmtp.Server.Auth;
using Huherko.FakeSmtp.Server.Listeners;
using System.Collections.Concurrent;

namespace Huherko.FakeSmtp.Server
{
    internal class FakeSmtpServer : IFakeSmtpServer, IHostedService, IListenerHost
    {
        private readonly ILogger log = Log.ForContext<FakeSmtpServer>();
        private readonly OAuth2TokenValidator oauth2TokenValidator;
        private readonly MailboxRouter mailboxRouter;

        public FakeSmtpServer(IServiceScopeFactory serviceScopeFactory, IOptionsMonitor<Settings.ServerOptions> serverOptions,
            IOptionsMonitor<RelayOptions> relayOptions, INotificationsSender notificationsHub, Func<RelayOptions, SmtpClient> relaySmtpClientFactory,
            ITaskQueue taskQueue, ScriptingHost scriptingHost, ListenerManager listenerManager = null,
            Retention.RetentionStatus retentionStatus = null, Relay.IRelayRuleProvider relayRuleProvider = null)
        {
            this.relayRuleProvider = relayRuleProvider ?? new Relay.EfRelayRuleProvider(serviceScopeFactory);
            this.retentionStatus = retentionStatus;
            this.notificationsHub = notificationsHub;
            this.serverOptions = serverOptions;
            this.relayOptions = relayOptions;
            this.serviceScopeFactory = serviceScopeFactory;
            this.relaySmtpClientFactory = relaySmtpClientFactory;
            this.taskQueue = taskQueue;
            this.scriptingHost = scriptingHost;
            this.oauth2TokenValidator = new OAuth2TokenValidator(log);
            this.mailboxRouter = new MailboxRouter();

            // Etap 11a (ADR-030): wszystkie instancje SMTP (domyślna z ServerOptions + dodatkowe z bazy) prowadzi ListenerManager.
            var localAddresses = new LocalAddressProvider();
            this.listeners = listenerManager ?? new ListenerManager(new EfListenerStore(serviceScopeFactory), serverOptions,
                new ListenerValidator(localAddresses), localAddresses);
            this.listeners.RegisterHost(this);

            taskQueue.Start();
            StartWatchingServerOptionsForChanges();
        }

        private void StartWatchingServerOptionsForChanges()
        {
            IDisposable eventHandler = null;
            var obs = Observable.FromEvent<Settings.ServerOptions>(e => eventHandler = this.serverOptions.OnChange(e), e => eventHandler.Dispose());
            obs.Throttle(TimeSpan.FromMilliseconds(100)).Subscribe(OnServerOptionsChanged);

            // Etap 10b (ADR-028): zmiana RelayOptions nie restartuje serwera, ale SPA musi od razu zobaczyć
            // nowy stan zewnętrznego relay (Compose/Reply/Relay, znacznik w pasku).
            IDisposable relayEventHandler = null;
            var relayObs = Observable.FromEvent<RelayOptions>(e => relayEventHandler = this.relayOptions.OnChange(e), e => relayEventHandler?.Dispose());
            relayObs.Throttle(TimeSpan.FromMilliseconds(100)).Subscribe(_ =>
            {
                try
                {
                    this.notificationsHub.OnServerChanged().Wait();
                }
                catch (Exception e)
                {
                    log.Warning(e, "Failed to notify clients about relay options change");
                }
            });
        }

        private void OnServerOptionsChanged(Settings.ServerOptions arg1)
        {
            if (arg1.IsDeepEqual(this.lastStartOptions))
            {
                return;
            }

            if (this.IsRunning)
            {
                // Opcje globalne (host, AUTH, certyfikat, limit rozmiaru) są wbudowane w każdą instancję, więc restart obejmuje
                // też listenery z bazy.
                log.Information("ServerOptions changed. Restarting server...");
                Stop();
                TryStart();
            }
            else
            {
                log.Information("ServerOptions changed.");
            }
        }

        private Rnwood.SmtpServer.SmtpServer CreateSmtpServer(ListenerSpec spec)
        {
            Settings.ServerOptions serverOptionsValue = serverOptions.CurrentValue;
            TlsMode tlsMode = spec.TlsMode;
            // Listener domyślny jak upstream (certyfikat także dla Pop3TlsMode); dodatkowy tylko gdy ma TLS.
            X509Certificate2 cert = spec.IsDefault || tlsMode != TlsMode.None
                ? CertificateHelper.GetTlsCertificate(serverOptionsValue with { TlsMode = tlsMode }, log)
                : null;

            IPAddress bindAddress = spec.BindAddress;
            if (bindAddress == null && !string.IsNullOrWhiteSpace(serverOptionsValue.BindAddress))
            {
                if (!IPAddress.TryParse(serverOptionsValue.BindAddress, out bindAddress))
                {
                    throw new ArgumentException($"Invalid bind address: {serverOptionsValue.BindAddress}");
                }
            }

            var builder = Rnwood.SmtpServer.ServerOptions.Builder()
                .WithAllowRemoteConnections(serverOptionsValue.AllowRemoteConnections)
                .WithEnableIpV6(!serverOptionsValue.DisableIPv6)
                .WithDomainName(serverOptionsValue.HostName)
                .WithPort(spec.Port)
                .WithRequireAuthentication(serverOptionsValue.AuthenticationRequired)
                .WithNonSecureAuthMechanisms(serverOptionsValue.SmtpEnabledAuthTypesWhenNotSecureConnection.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                .WithSecureAuthMechanisms(serverOptionsValue.SmtpEnabledAuthTypesWhenSecureConnection.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                .WithImplicitTlsCertificate(tlsMode == TlsMode.ImplicitTls ? cert : null)
                .WithStartTlsCertificate(tlsMode == TlsMode.StartTls ? cert : null)
                .WithSslProtocols(!string.IsNullOrWhiteSpace(serverOptionsValue.SslProtocols) 
                    ? serverOptionsValue.SslProtocols.Split(",", StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Select(s => Enum.Parse<SslProtocols>(s, true)).Aggregate((current, protocol) => current | protocol) 
                    : SslProtocols.None)
                .WithMaxMessageSize(serverOptionsValue.MaxMessageSize);

            if (bindAddress != null)
            {
                builder.WithBindAddress(bindAddress);
            }

            if (!string.IsNullOrWhiteSpace(serverOptionsValue.TlsCipherSuites))
            {
                var cipherSuites = serverOptionsValue.TlsCipherSuites.Split(",", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(s => Enum.Parse<TlsCipherSuite>(s, true))
                    .ToArray();
                builder.WithTlsCipherSuites(cipherSuites);
            }

            var smtpServer = new Rnwood.SmtpServer.SmtpServer(builder.Build());
            smtpServer.MaxConnections = Math.Max(0, serverOptionsValue.MaxConnections);
            smtpServer.MaxConnectionsPerClient = Math.Max(0, serverOptionsValue.MaxConnectionsPerClient);
            smtpServer.MessageCompletedEventHandler += OnMessageCompleted;
            smtpServer.MessageReceivedEventHandler += OnMessageReceived;
            smtpServer.SessionCompletedEventHandler += OnSessionCompleted;
            smtpServer.SessionStartedHandler += OnSessionStarted;
            smtpServer.AuthenticationCredentialsValidationRequiredEventHandler += OnAuthenticationCredentialsValidationRequired;
            smtpServer.IsRunningChanged += OnIsRunningChanged;
            ((Rnwood.SmtpServer.ServerOptions)smtpServer.Options).MessageStartEventHandler += OnMessageStart;

            ((Rnwood.SmtpServer.ServerOptions)smtpServer.Options).MessageRecipientAddingEventHandler += OnMessageRecipientAddingEventHandler;
            ((Rnwood.SmtpServer.ServerOptions)smtpServer.Options).CommandReceivedEventHandler += OnCommandReceived;
            return smtpServer;
        }

        // ---------------------------------------------------------------- IListenerHost (etap 11a, ADR-030)

        ListenerProtocol IListenerHost.Protocol => ListenerProtocol.SMTP;

        ListenerSpec IListenerHost.GetDefaultSpec() => DefaultListeners.Smtp(serverOptions.CurrentValue);

        IRunningListener IListenerHost.Start(ListenerSpec spec)
        {
            var smtpServer = CreateSmtpServer(spec);
            smtpServer.Start();
            return new RunningSmtpListener(smtpServer);
        }

        /// <summary>Jedna instancja <see cref="Rnwood.SmtpServer.SmtpServer"/> dla jednego listenera.</summary>
        private sealed class RunningSmtpListener : IRunningListener
        {
            private readonly Rnwood.SmtpServer.SmtpServer server;

            public RunningSmtpListener(Rnwood.SmtpServer.SmtpServer server)
            {
                this.server = server;
            }

            public bool IsRunning => server.IsRunning;

            public IPEndPoint[] Endpoints => server.IsRunning ? server.ListeningEndpoints : Array.Empty<IPEndPoint>();

            public void Stop() => server.Stop(true);
        }

        /// <summary>Menedżer listenerów (rejestrowany w DI jako ten sam obiekt).</summary>
        internal ListenerManager Listeners => listeners;

        private Task OnCommandReceived(object sender, CommandEventArgs e)
        {
            if (!scriptingHost.HasValidateCommandExpression)
            {
                return Task.CompletedTask;
            }

            using var scope = serviceScopeFactory.CreateScope();
            FakeSmtpDbContext dbContext = scope.ServiceProvider.GetService<FakeSmtpDbContext>();
            Session dbSession = dbContext.Sessions.Find(activeSessionsToDbId[e.Connection.Session]);

            var apiSession = new ApiModel.Session(dbSession);

            var errorResponse = scriptingHost.ValidateCommand(e.Command, apiSession, e.Connection);

            if (errorResponse != null)
            {
                throw new SmtpServerException(errorResponse);
            }

            return Task.CompletedTask;
        }

        private Task OnMessageRecipientAddingEventHandler(object sender, RecipientAddingEventArgs e)
        {
            if (RecipientLimit.IsExceeded(serverOptions.CurrentValue.MaxRecipientsPerMessage, e.Message.Recipients.Count))
            {
                throw new SmtpServerException(new SmtpResponse(452, "Too many recipients"));
            }

            var sessionId = activeSessionsToDbId[e.Message.Session];
            using var scope = serviceScopeFactory.CreateScope();
            FakeSmtpDbContext dbContext = scope.ServiceProvider.GetService<FakeSmtpDbContext>();
            var session = dbContext.Sessions.AsNoTracking().Single(s => s.Id == sessionId);
            var apiSession = new ApiModel.Session(session);

            if (!this.scriptingHost.ValidateRecipient(apiSession, e.Recipient, e.Connection))
            {
                throw new SmtpServerException(new SmtpResponse(StandardSmtpResponseCode.RecipientRejected, "Recipient rejected"));
            }

            return Task.CompletedTask;
        }

        private Task OnMessageStart(object sender, MessageStartEventArgs e)
        {
            if (this.serverOptions.CurrentValue.SecureConnectionRequired && !e.Session.SecureConnection)
            {
                throw new SmtpServerException(new SmtpResponse(451, "Secure connection required"));
            }

            if (this.serverOptions.CurrentValue.AuthenticationRequired && !e.Session.Authenticated)
            {
                throw new SmtpServerException(new SmtpResponse(StandardSmtpResponseCode.AuthenticationRequired, "Authentication is required"));
            }

            return Task.CompletedTask;
        }

        private void OnIsRunningChanged(object sender, EventArgs e)
        {
            if (((Rnwood.SmtpServer.SmtpServer)sender).IsRunning) return;
            log.Information("SMTP server stopped.");
            this.notificationsHub.OnServerChanged().Wait();
        }

        private async Task OnMessageCompleted(object sender, ConnectionEventArgs e)
        {
            if (!scriptingHost.HasValidateMessageExpression)
            {
                return;
            }

            using var scope = serviceScopeFactory.CreateScope();
            var mimeProcessingService = scope.ServiceProvider.GetService<MimeProcessingService>();
            Message message = new MessageConverter(mimeProcessingService).ConvertAsync(await e.Connection.CurrentMessage.ToMessage(), e.Connection.CurrentMessage.Recipients.ToArray()).Result;

            var apiMessage = new ApiModel.Message(message);

            FakeSmtpDbContext dbContext = scope.ServiceProvider.GetService<FakeSmtpDbContext>();
            Session dbSession = dbContext.Sessions.Find(activeSessionsToDbId[e.Connection.Session]);

            var apiSession = new ApiModel.Session(dbSession);

            var errorResponse = scriptingHost.ValidateMessage(apiMessage, apiSession, e.Connection);

            if (errorResponse != null)
            {
                throw new SmtpServerException(errorResponse);
            }
        }

        public void Stop()
        {
            log.Information("SMTP server stopping...");
            this.listeners.StopProtocol(ListenerProtocol.SMTP);
        }


        private void DoCleanup()
        {
            //Mark sessions as ended.
            using var scope = serviceScopeFactory.CreateScope();
            FakeSmtpDbContext dbContext = scope.ServiceProvider.GetService<FakeSmtpDbContext>();
            dbContext.Sessions.Where(s => !s.EndDate.HasValue).ExecuteUpdate(u => u.SetProperty(s => s.EndDate, DateTime.Now));

            //Find mailboxes in config not in DB and create
            var serverOptionsCurrentValue = this.serverOptions.CurrentValue;
            var configuredMailboxesAndDefault = serverOptionsCurrentValue.Mailboxes.Concat(new[] { new MailboxOptions { Name = MailboxOptions.DEFAULTNAME } });
            var dbMailboxes = dbContext.Mailboxes.ToList();
            foreach (MailboxOptions mailbox in configuredMailboxesAndDefault)
            {
                var dbMailbox = dbMailboxes.FirstOrDefault(m => m.Name == mailbox.Name);
                if (dbMailbox == null)
                {
                    log.Information("Creating mailbox {name}", mailbox.Name);
                    dbMailbox = new Mailbox
                    {
                        Name = mailbox.Name
                    };
                    dbContext.Add(dbMailbox);
                }
            }
            
            dbContext.SaveChanges();
            
            // Ensure default folders exist for each mailbox
            var allMailboxes = dbContext.Mailboxes.Include(m => m.MailboxFolders).ToList();
            foreach (var mailbox in allMailboxes)
            {
                if (!mailbox.MailboxFolders.Any(f => f.Name == MailboxFolder.INBOX))
                {
                    log.Information("Creating INBOX folder for mailbox {mailboxName}", mailbox.Name);
                    dbContext.MailboxFolders.Add(new MailboxFolder
                    {
                        Name = MailboxFolder.INBOX,
                        MailboxId = mailbox.Id,
                        Mailbox = mailbox
                    });
                }
                
                if (!mailbox.MailboxFolders.Any(f => f.Name == MailboxFolder.SENT))
                {
                    log.Information("Creating Sent folder for mailbox {mailboxName}", mailbox.Name);
                    dbContext.MailboxFolders.Add(new MailboxFolder
                    {
                        Name = MailboxFolder.SENT,
                        MailboxId = mailbox.Id,
                        Mailbox = mailbox
                    });
                }
            }

            //Find configuredMailboxesAndDefault in DB not in config and delete
            foreach (var dbMailbox in dbMailboxes)
            {
                if (!configuredMailboxesAndDefault.Any(m => m.Name == dbMailbox.Name))
                {
                    log.Information("Deleting mailbox {name}", dbMailbox.Name);
                    dbContext.Remove(dbMailbox);
                }
            }
            dbContext.SaveChanges();

            var defaultMailbox = dbContext.Mailboxes.FirstOrDefault(m => m.Name == MailboxOptions.DEFAULTNAME);
            foreach (var messageWithoutMailbox in dbContext.Messages.Where(m => m.Mailbox == null))
            {
                messageWithoutMailbox.Mailbox = defaultMailbox;
            }
            
            // Migrate existing messages without folder assignment to INBOX
            var messagesWithoutFolders = dbContext.Messages
                .Include(m => m.Mailbox)
                .ThenInclude(mb => mb.MailboxFolders)
                .Where(m => m.MailboxFolder == null && m.Mailbox != null)
                .ToList();
                
            foreach (var message in messagesWithoutFolders)
            {
                var inboxFolder = message.Mailbox.MailboxFolders.FirstOrDefault(f => f.Name == MailboxFolder.INBOX);
                if (inboxFolder != null)
                {
                    message.MailboxFolder = inboxFolder;
                    message.MailboxFolderId = inboxFolder.Id;
                }
            }
            dbContext.SaveChanges();

            TrimMessages(dbContext, dbMailboxes);
            dbContext.SaveChanges();

            TrimSessions(dbContext);
            dbContext.SaveChanges();

            this.notificationsHub.OnAllMessagesChanged().Wait();
            this.notificationsHub.OnSessionsChanged().Wait();
            this.notificationsHub.OnMailboxesChanged().Wait();

        }

        private async Task OnAuthenticationCredentialsValidationRequired(object sender, AuthenticationCredentialsValidationEventArgs e)
        {


            var sessionId = activeSessionsToDbId[e.Session];
            using var scope = serviceScopeFactory.CreateScope();
            FakeSmtpDbContext dbContext = scope.ServiceProvider.GetService<FakeSmtpDbContext>();
            var session = dbContext.Sessions.Single(s => s.Id == sessionId);

            var apiSession = new ApiModel.Session(session);

            AuthenticationResult? result = scriptingHost.ValidateCredentials(apiSession, e.Credentials, e.Connection);

            if (result == null && this.serverOptions.CurrentValue.SmtpAllowAnyCredentials)
            {
                this.log.Information("SMTP authentication successful - any credentials allowed. ClientAddress: {clientAddress}", 
                    e.Session.ClientAddress);
                result = AuthenticationResult.Success;
            }

            if (result == null)
            {
                // Check if credentials support OAuth2 token validation
                if (e.Credentials is IAuthenticationCredentialsCanValidateWithToken tokenCreds)
                {
                    // OAuth2/XOAUTH2 validation
                    var authority = serverOptions.CurrentValue.OAuth2Authority;
                    var audience = serverOptions.CurrentValue.OAuth2Audience;
                    var issuer = serverOptions.CurrentValue.OAuth2Issuer;

                    if (Server.Identity.ApiTokenFormat.TryParse(tokenCreds.AccessToken, out _))
                    {
                        // RA-008: token API konta (fakesmtp_...) jako token dostępu; jedyna droga SMTP dla kont z wymaganym passkey.
                        var (tokenOutcome, _) = await Server.MailAccess.MailAuthenticator.LoginWithTokenAsync(
                            scope.ServiceProvider.GetService<Server.Identity.IApiTokenService>(), tokenCreds.Username, tokenCreds.AccessToken,
                            Server.MailAccess.MailProtocol.Smtp);
                        result = tokenOutcome == Server.MailAccess.MailLoginOutcome.Failed ? AuthenticationResult.Failure : AuthenticationResult.Success;
                        this.log.Information("SMTP OAuth2 API token authentication {outcome}. ClientAddress: {clientAddress}",
                            result == AuthenticationResult.Success ? "successful" : "failed", e.Session.ClientAddress);
                    }
                    else if (!string.IsNullOrWhiteSpace(authority))
                    {
                        // Validate token with IDP
                        var (isValid, subject, error) = await oauth2TokenValidator.ValidateTokenAsync(
                            tokenCreds.AccessToken, 
                            authority, 
                            audience, 
                            issuer);

                        if (isValid)
                        {
                            // Check if subject matches username (case-insensitive)
                            if (subject.Equals(tokenCreds.Username, StringComparison.OrdinalIgnoreCase))
                            {
                                // O3 (ADR-040): login musi być włączonym kontem z bazy albo wpisem przestarzałej listy Users.
                                if (await Server.SmtpAuth.SmtpPasswordAuthenticator.IsKnownUserAsync(dbContext, tokenCreds.Username, serverOptions.CurrentValue.Users))
                                {
                                    result = AuthenticationResult.Success;
                                    this.log.Information("SMTP OAuth2 authentication successful. Username: {username}, Subject: {subject}, ClientAddress: {clientAddress}", 
                                        tokenCreds.Username, subject, e.Session.ClientAddress);
                                }
                                else
                                {
                                    result = AuthenticationResult.Failure;
                                    this.log.Warning("SMTP OAuth2 authentication failed - username not in configured users list. Username: {username}, Subject: {subject}, ClientAddress: {clientAddress}", 
                                        tokenCreds.Username, subject, e.Session.ClientAddress);
                                }
                            }
                            else
                            {
                                result = AuthenticationResult.Failure;
                                this.log.Warning("SMTP OAuth2 authentication failed - subject mismatch. Username: {username}, Subject: {subject}, ClientAddress: {clientAddress}", 
                                    tokenCreds.Username, subject, e.Session.ClientAddress);
                            }
                        }
                        else
                        {
                            result = AuthenticationResult.Failure;
                            this.log.Warning("SMTP OAuth2 authentication failed - token validation failed. Username: {username}, Error: {error}, ClientAddress: {clientAddress}", 
                                tokenCreds.Username, error, e.Session.ClientAddress);
                        }
                    }
                    else
                    {
                        // OAuth2Authority not configured - fail authentication
                        result = AuthenticationResult.Failure;
                        this.log.Warning("SMTP OAuth2 authentication failed - OAuth2Authority not configured. Username: {username}, ClientAddress: {clientAddress}", 
                            tokenCreds.Username, e.Session.ClientAddress);
                    }
                }
                else if (e.Credentials is IAuthenticationCredentialsCanValidateWithPassword val)
                {
                    // Password-based validation (PLAIN, LOGIN, CRAM-MD5). O3 (ADR-040): najpierw konta z bazy, potem
                    // przestarzała lista ServerOptions.Users (tylko dla loginów spoza bazy).
                    var source = await Server.SmtpAuth.SmtpPasswordAuthenticator.ValidateAsync(
                        scope.ServiceProvider.GetService<Server.Identity.IAccountService>(), dbContext, val, serverOptions.CurrentValue.Users,
                        e.Session.ClientAddress?.ToString());
                    if (source != Server.SmtpAuth.SmtpAuthSource.None)
                    {
                        result = AuthenticationResult.Success;
                        this.log.Information("SMTP authentication successful. Username: {username}, Source: {source}, ClientAddress: {clientAddress}", 
                            val.Username, source, e.Session.ClientAddress);

                    }
                    else
                    {
                        result = AuthenticationResult.Failure;
                        this.log.Warning("SMTP authentication failed - invalid credentials. Username: {username}, ClientAddress: {clientAddress}", 
                            val.Username, e.Session.ClientAddress);
                    }
                }
                else
                {
                    result = AuthenticationResult.Failure;
                    this.log.Warning("SMTP authentication failed - unsupported credential type. CredentialType: {credentialType}, ClientAddress: {clientAddress}", 
                        e.Credentials.Type, e.Session.ClientAddress);
                }
            }

            e.AuthenticationResult = result.Value;
        }


        private readonly IOptionsMonitor<Settings.ServerOptions> serverOptions;
        private readonly IOptionsMonitor<RelayOptions> relayOptions;
        // Etap 11a: sesje z wielu instancji SMTP naraz, więc słownik współbieżny.
        private readonly IDictionary<ISession, Guid> activeSessionsToDbId = new ConcurrentDictionary<ISession, Guid>();
        private readonly ScriptingHost scriptingHost;

        private static async Task UpdateDbSession(ISession session, Session dbSession)
        {
            dbSession.StartDate = session.StartDate;
            dbSession.EndDate = session.EndDate;
            dbSession.ClientAddress = session.ClientAddress.ToString();
            dbSession.ClientName = session.ClientName;
            dbSession.NumberOfMessages = (await session.GetMessages()).Count;
            dbSession.Log = (await session.GetLog()).ReadToEnd();
            dbSession.SessionErrorType = session.SessionErrorType;
            dbSession.SessionError = session.SessionError?.Message;
        }

        private async Task OnSessionStarted(object sender, SessionEventArgs e)
        {
            log.Information("SMTP session started. ClientAddress: {clientAddress}", 
                e.Session.ClientAddress);
            await taskQueue.QueueTask(() =>
            {
                using var scope = serviceScopeFactory.CreateScope();
                FakeSmtpDbContext dbContext = scope.ServiceProvider.GetService<FakeSmtpDbContext>();

                Session dbSession = new Session();
                UpdateDbSession(e.Session, dbSession).Wait();
                dbContext.Sessions.Add(dbSession);
                dbContext.SaveChanges();

                activeSessionsToDbId[e.Session] = dbSession.Id;
                
                notificationsHub.OnSessionUpdated(dbSession.Id).Wait();
            }, false).ConfigureAwait(false);
        }

        private async Task OnSessionCompleted(object sender, SessionEventArgs e)
        {
            int messageCount = (await e.Session.GetMessages()).Count;
            var duration = e.Session.EndDate.HasValue 
                ? (e.Session.EndDate.Value - e.Session.StartDate).TotalMilliseconds 
                : 0;
            log.Information("SMTP session completed. ClientAddress: {clientAddress}, MessageCount: {messageCount}, Duration: {duration}ms", 
                e.Session.ClientAddress, messageCount, duration);


            await taskQueue.QueueTask(() =>
            {
                using var scope = serviceScopeFactory.CreateScope();
                FakeSmtpDbContext dbContext = scope.ServiceProvider.GetService<FakeSmtpDbContext>();

                Session dbSession = dbContext.Sessions.Find(activeSessionsToDbId[e.Session]);
                UpdateDbSession(e.Session, dbSession).Wait();
                dbContext.SaveChanges();

                TrimSessions(dbContext);
                dbContext.SaveChanges();

                activeSessionsToDbId.Remove(e.Session);

                notificationsHub.OnSessionUpdated(dbSession.Id).Wait();
                notificationsHub.OnSessionsChanged().Wait();
            }, false).ConfigureAwait(false);
        }


        /// <summary>S11-013: a session whose client is still connected. Its row is needed until the client disconnects.</summary>
        public bool IsSessionActive(Guid id) => activeSessionsToDbId.Values.Contains(id);

        public Task DeleteSession(Guid id)
        {
            return taskQueue.QueueTask(() =>
            {
                using var scope = serviceScopeFactory.CreateScope();
                FakeSmtpDbContext dbContext = scope.ServiceProvider.GetService<FakeSmtpDbContext>();
                Session session = IsSessionActive(id) ? null : dbContext.Sessions.SingleOrDefault(s => s.Id == id);
                if (session != null)
                {
                    dbContext.Sessions.Remove(session);
                    dbContext.SaveChanges();
                    notificationsHub.OnSessionsChanged().Wait();
                }
            }, true);
        }

        public Task DeleteAllSessions()
        {
            return taskQueue.QueueTask(() =>
            {
                using var scope = serviceScopeFactory.CreateScope();
                FakeSmtpDbContext dbContext = scope.ServiceProvider.GetService<FakeSmtpDbContext>();
                dbContext.Sessions.RemoveRange(dbContext.Sessions.Where(s => s.EndDate.HasValue));
                dbContext.SaveChanges();
                notificationsHub.OnSessionsChanged().Wait();
            }, true);
        }

        private async Task OnMessageReceived(object sender, MessageEventArgs e)
        {
            log.Information("SMTP message received. ClientAddress: {clientAddress}, From: {messageFrom}, To: {messageTo}, SecureConnection: {secure}, DeclaredSize: {size}",
                e.Message.Session.ClientAddress, e.Message.From, 
                string.Join(", ", e.Message.Recipients), e.Message.SecureConnection, e.Message.DeclaredMessageSize);

            var targetMailboxes = await GetTargetMailboxes(e.Message.Recipients, e.Message.Session, e.Message);

            if (!targetMailboxes.Any())
            {
                log.Warning("Message delivery failed - no matching mailboxes. Recipients: {recipients}, ClientAddress: {clientAddress}", 
                    string.Join(", ", e.Message.Recipients), e.Message.Session.ClientAddress);
                return;
            }

            foreach (var targetMailboxWithMatchedRecipients in targetMailboxes)
            {
                using var scope = serviceScopeFactory.CreateScope();
                var mimeProcessingService = scope.ServiceProvider.GetService<MimeProcessingService>();
                Message message = new MessageConverter(mimeProcessingService).ConvertAsync(e.Message, targetMailboxWithMatchedRecipients.ToArray()).Result;
                message.IsUnread = true;

                await taskQueue.QueueTask(() => ProcessMessage(message, e.Message.Session, targetMailboxWithMatchedRecipients), false).ConfigureAwait(false);
            }
        }

        private async Task<ILookup<MailboxOptions, string>> GetTargetMailboxes(IEnumerable<string> recipients, ISession messageSession, IMessage message)
        {
            // Extract authenticated user information
            string authenticatedUsername = null;
            string userDefaultMailbox = null;
            
            if (messageSession.Authenticated && messageSession.AuthenticationCredentials is IAuthenticationCredentialsCanValidateWithPassword credentials)
            {
                authenticatedUsername = credentials.Username;
                // ADR-079: najpierw konto z bazy (AppUser.DefaultMailbox), potem przestarzała lista ServerOptions.Users.
                string normalizedLogin = AppUser.NormalizeUserName(authenticatedUsername);
                bool isDatabaseAccount = false;
                if (!string.IsNullOrEmpty(normalizedLogin))
                {
                    using IServiceScope accountScope = serviceScopeFactory.CreateScope();
                    FakeSmtpDbContext accountDb = accountScope.ServiceProvider.GetRequiredService<FakeSmtpDbContext>();
                    var account = await accountDb.AppUsers.AsNoTracking()
                        .Where(u => u.NormalizedUserName == normalizedLogin)
                        .Select(u => new { u.DefaultMailbox })
                        .FirstOrDefaultAsync();
                    if (account != null)
                    {
                        isDatabaseAccount = true;
                        userDefaultMailbox = account.DefaultMailbox;
                    }
                }

                if (!isDatabaseAccount)
                {
                    UserOptions userOptions = serverOptions.CurrentValue.Users.FirstOrDefault(u => string.Equals(u.Username, authenticatedUsername, StringComparison.OrdinalIgnoreCase));

                    if (userOptions != null)
                    {
                        userDefaultMailbox = userOptions.DefaultMailbox;
                    }
                }
            }
            
            // Legacy support: If DeliverMessagesToUsersDefaultMailbox is enabled and user is authenticated,
            // route all messages to user's default mailbox (bypassing all other routing rules)
            // Opcja jest [Obsolete] w upstream, ale nadal obsługiwana (domyślnie true), więc świadomie ją czytamy.
#pragma warning disable CS0618
            bool deliverToUsersDefaultMailbox = serverOptions.CurrentValue.DeliverMessagesToUsersDefaultMailbox;
#pragma warning restore CS0618
            if (deliverToUsersDefaultMailbox && !string.IsNullOrWhiteSpace(authenticatedUsername))
            {
                MailboxOptions defaultMailboxOptions = new MailboxOptions { Name = MailboxOptions.DEFAULTNAME, Recipients = "*" };
                MailboxOptions mailboxOption = defaultMailboxOptions;

                if (!string.IsNullOrWhiteSpace(userDefaultMailbox) && !string.Equals(userDefaultMailbox, MailboxOptions.DEFAULTNAME, StringComparison.OrdinalIgnoreCase))
                {
                    mailboxOption = serverOptions.CurrentValue.Mailboxes.FirstOrDefault(m => string.Equals(m.Name, userDefaultMailbox, StringComparison.OrdinalIgnoreCase));

                    if (mailboxOption == null)
                    {
                        log.Warning("Mailbox '{userDefaultMailbox}' was not found. Falling back to default mailbox", userDefaultMailbox);
                        mailboxOption = defaultMailboxOptions;
                    }
                }

                return recipients.ToLookup(_ => mailboxOption, recipient => recipient);
            }

            // Parse message headers for header-based filtering
            Dictionary<string, string> messageHeaders = null;
            bool headersNeeded = serverOptions.CurrentValue.Mailboxes.Any(m => m.HeaderFilters != null && m.HeaderFilters.Length > 0);
            
            if (headersNeeded)
            {
                messageHeaders = await ParseMessageHeaders(message);
            }

            // Extract source information from the session
            string clientHostname = messageSession.ClientName;
            string clientAddress = messageSession.ClientAddress.ToString();

            // Use the router to find mailboxes for each recipient
            var mailboxes = serverOptions.CurrentValue.Mailboxes.Concat(new[] { new MailboxOptions { Name = MailboxOptions.DEFAULTNAME, Recipients = "*" } });
            
            List<(MailboxOptions,string)> targetMailboxesWithMatchedRecipient = new List<(MailboxOptions, string)>();
            foreach (var to in recipients)
            {
                var targetMailbox = mailboxRouter.FindMailboxForRecipient(to, mailboxes, clientHostname, clientAddress, messageHeaders, authenticatedUsername, userDefaultMailbox);

                if (targetMailbox != null)
                {
                    targetMailboxesWithMatchedRecipient.Add((targetMailbox, to));
                }
                else
                {
                    log.Warning("Message recipient {recipient} did not match any mailbox recipients", to);
                }
            }

            return targetMailboxesWithMatchedRecipient.ToLookup(t => t.Item1, t=> t.Item2);
        }

        private async Task<Dictionary<string, string>> ParseMessageHeaders(IMessage message)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            
            try
            {
                using (Stream messageData = await message.GetData())
                {
                    // Use MimeKit to parse headers efficiently
                    // MimeContentStorage.Source (dawniej persistent: true): treść części odwołuje się do strumienia
                    // zamiast kopiowania do pamięci, co wystarcza do odczytu nagłówków przy routingu.
                    var mimeMessage = await MimeMessage.LoadAsync(messageData, MimeContentStorage.Source);
                    
                    foreach (var header in mimeMessage.Headers)
                    {
                        // Store only the first occurrence of each header (case-insensitive)
                        if (!headers.ContainsKey(header.Field))
                        {
                            headers[header.Field] = header.Value;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                log.Warning(ex, "Failed to parse message headers for filtering; falling back to recipient-based routing only");
            }
            
            return headers;
        }


        /// <summary>
        /// A relay target that is this server's own SMTP listener makes the relay connect to itself and wait for a
        /// banner it can never send while it is busy relaying (loop). Such a target is rejected with a clear error.
        /// </summary>
        internal void EnsureNotOwnListener(RelayOptions options)
        {
            if (options == null || string.IsNullOrWhiteSpace(options.SmtpServer) || !IsOwnSmtpListener(options.SmtpServer, options.SmtpPort))
            {
                return;
            }

            throw new InvalidOperationException(
                $"Relay target {options.SmtpServer}:{options.SmtpPort} is this server's own SMTP listener. Relaying to itself would loop; choose a different target server in the relay rule.");
        }

        private bool IsOwnSmtpListener(string host, int port)
        {
            IPEndPoint[] own;
            try { own = listeners?.GetEndpoints(ListenerProtocol.SMTP) ?? Array.Empty<IPEndPoint>(); }
            catch { return false; }
            var sameStrongPort = own.Where(e => e.Port == port).ToList();
            if (sameStrongPort.Count == 0)
            {
                return false;
            }

            IPAddress[] targets;
            try
            {
                targets = IPAddress.TryParse(host, out var literal) ? new[] { literal } : Dns.GetHostAddresses(host);
            }
            catch
            {
                return false; // unresolvable: the connection will fail by itself
            }

            var local = new HashSet<IPAddress>(NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(u => u.Address)).Select(a => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a));
            foreach (var t0 in targets)
            {
                IPAddress t = t0.IsIPv4MappedToIPv6 ? t0.MapToIPv4() : t0;
                bool isLocal = IPAddress.IsLoopback(t) || local.Contains(t);
                if (!isLocal)
                {
                    continue;
                }

                foreach (var e in sameStrongPort)
                {
                    IPAddress l = e.Address.IsIPv4MappedToIPv6 ? e.Address.MapToIPv4() : e.Address;
                    if (IPAddress.Any.Equals(l) || IPAddress.IPv6Any.Equals(l) || l.Equals(t) || (IPAddress.IsLoopback(l) && IPAddress.IsLoopback(t)))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<Task, byte> pendingRelays = new();

        /// <summary>Completes when all relay deliveries started so far have finished (used by tests and shutdown).</summary>
        internal Task WaitForPendingRelaysAsync() => Task.WhenAll(pendingRelays.Keys.ToArray());

        /// <summary>Deliveries that run at the same time; each one can hold a thread for the whole relay timeout.</summary>
        private const int MaxParallelRelays = 8;

        private readonly SemaphoreSlim relaySlots = new(MaxParallelRelays);

        private void StartBackgroundRelay(Message message, string mailboxName)
        {
            // S11-012: the task is registered before it can finish and removed by a continuation. Before, a fast relay could remove itself
            // first and then stay registered for good, together with the whole message.
            Task task = RelayInBackgroundAsync(message, mailboxName);
            pendingRelays[task] = 0;
            task.ContinueWith(t => pendingRelays.TryRemove(t, out _), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private async Task RelayInBackgroundAsync(Message message, string mailboxName)
        {
            await Task.Yield();
            await relaySlots.WaitAsync().ConfigureAwait(false);
            try
            {
                RelayStoredMessage(message, mailboxName);
            }
            catch (Exception e)
            {
                log.Error(e, "Background relay failed. MessageId: {messageId}", message.Id);
            }
            finally
            {
                relaySlots.Release();
            }
        }

        private void RelayStoredMessage(Message message, string mailboxName)
        {
            var relayResult = TryRelayMessage(message, null);
            string relayError = string.Join("\n", relayResult.Exceptions.Select(e => e.Key + ": " + e.Value.Message));
            if (relayError.Length == 0 && !relayResult.WasRelayed)
            {
                return;
            }

            using var scope = serviceScopeFactory.CreateScope();
            FakeSmtpDbContext dbContext = scope.ServiceProvider.GetService<FakeSmtpDbContext>();
            Message stored = dbContext.Messages.Find(message.Id);
            if (stored == null)
            {
                return; // removed (e.g. by retention) before relay finished
            }

            stored.RelayError = relayError;
            foreach (var relay in relayResult.RelayRecipients)
            {
                dbContext.Set<MessageRelay>().Add(new MessageRelay { MessageId = stored.Id, SendDate = DateTime.UtcNow, To = relay.Email });
            }
            dbContext.SaveChanges();

            var audience = notificationsHub.GetAudienceAsync(dbContext, new[] { stored.Id }).GetAwaiter().GetResult();
            notificationsHub.SendMessagesChangedAsync(mailboxName, audience).Wait();
        }

        private bool ShouldDeliverToStdout(string mailboxName)
        {
            var deliverToStdout = serverOptions.CurrentValue.DeliverToStdout;
            
            if (string.IsNullOrWhiteSpace(deliverToStdout))
            {
                return false;
            }

            // If "*", deliver all mailboxes to stdout
            if (deliverToStdout.Trim() == "*")
            {
                return true;
            }

            // Check if mailbox name is in the comma-separated list
            var mailboxNames = deliverToStdout.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(m => m.Trim());
            
            return mailboxNames.Contains(mailboxName, StringComparer.OrdinalIgnoreCase);
        }

        void ProcessMessage(Message message, ISession session, IGrouping<MailboxOptions, string> targetMailboxWithRecipients)
        {
            log.Information("Processing received message for mailbox '{mailbox}' for recipients '{recipients}'", targetMailboxWithRecipients.Key.Name, targetMailboxWithRecipients.ToArray());
            using var scope = serviceScopeFactory.CreateScope();
            FakeSmtpDbContext dbContext = scope.ServiceProvider.GetService<FakeSmtpDbContext>();
            
            message.Session = dbContext.Sessions.Find(activeSessionsToDbId[session]);
            message.Mailbox = dbContext.Mailboxes.FirstOrDefault(m => m.Name == targetMailboxWithRecipients.Key.Name);
            
            // Assign message to INBOX folder by default for SMTP received messages
            if (message.Mailbox != null)
            {
                var inboxFolder = dbContext.MailboxFolders.FirstOrDefault(f => f.MailboxId == message.Mailbox.Id && f.Name == MailboxFolder.INBOX);
                if (inboxFolder != null)
                {
                    message.MailboxFolder = inboxFolder;
                    message.MailboxFolderId = inboxFolder.Id;
                }
            }
            
            // Relay runs in the background after the message is stored (see StartBackgroundRelay): an unreachable
            // or slow relay target must never delay the SMTP reply to the sending client.
            message.ImapUid = ImapUidAllocator.AllocateNextUid(dbContext);
            
            dbContext.Messages.Add(message);
            
            // Update session warnings if message has bare line feeds
            if (message.HasBareLineFeed)
            {
                message.Session.HasBareLineFeed = true;
            }
            
            dbContext.SaveChanges();

            // ADR-060: reguły poczty użytkowników (tylko ich widok); błąd reguł nie blokuje przyjęcia wiadomości.
            try
            {
                var mailRules = scope.ServiceProvider.GetService<Server.MailRules.IUserMailRuleService>();
                mailRules?.ApplyToNewMessageAsync(message.Id).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                log.Warning(ex, "Applying user mail rules failed for message {MessageId}", message.Id);
            }

            // Etap 6 (ADR-023): zdarzenie tylko do użytkowników, którzy widzą nową wiadomość albo wiadomości
            // usuwane przez retencję (odbiorcy liczeni przed usunięciem).
            var trimmedIds = GetMessageIdsToTrim(dbContext, message.Mailbox);
            var audience = notificationsHub.GetAudienceAsync(dbContext, trimmedIds.Append(message.Id).ToArray()).GetAwaiter().GetResult();
            if (trimmedIds.Count > 0)
            {
                // Etap 14: licznik dla zbiorczego wpisu audytu w przebiegu retencji.
                retentionStatus?.AddCountTrimmed(dbContext.Messages.Where(m => trimmedIds.Contains(m.Id)).ExecuteDelete());
            }
            dbContext.SaveChanges();
            notificationsHub.SendMessagesChangedAsync(targetMailboxWithRecipients.Key.Name, audience).Wait();
            log.Information("Message processing completed. MessageId: {messageId}, Mailbox: {mailbox}, ImapUid: {imapUid}", 
                message.Id, message.Mailbox.Name, message.ImapUid);

            StartBackgroundRelay(message, targetMailboxWithRecipients.Key.Name);

            // Deliver to stdout if configured for this mailbox
            if (ShouldDeliverToStdout(targetMailboxWithRecipients.Key.Name))
            {
                lock (stdoutLock)
                {
                    // Output the raw message content to stdout
                    // Use a delimiter that is very unlikely to appear in email messages
                    Console.WriteLine("--- BEGIN FAKESMTP MESSAGE ---");
                    if (message.Data != null)
                    {
                        // Write raw message bytes to stdout
                        using (var stdout = Console.OpenStandardOutput())
                        {
                            stdout.Write(message.Data, 0, message.Data.Length);
                            stdout.Flush();
                        }
                        Console.WriteLine(); // Ensure delimiter is on new line
                    }
                    Console.WriteLine("--- END FAKESMTP MESSAGE ---");
                    Console.Out.Flush();

                    messagesDeliveredToStdoutCount++;
                    
                    // Check if we should exit after delivering this message
                    var exitAfter = serverOptions.CurrentValue.ExitAfterMessages;
                    if (exitAfter.HasValue && messagesDeliveredToStdoutCount >= exitAfter.Value)
                    {
                        log.Information("Delivered {count} messages to stdout. Exiting as configured by ExitAfterMessages.", messagesDeliveredToStdoutCount);
                        // Schedule application exit on a background thread to allow this method to complete
                        Task.Run(async () =>
                        {
                            await Task.Delay(100); // Give time for logs to flush
                            Environment.Exit(0);
                        });
                    }
                }
            }
        }

        public RelayResult TryRelayMessage(Message message, MailboxAddress[] overrideRecipients, Relay.RelayMode mode = Relay.RelayMode.Automatic)
        {
            var result = new RelayResult();
            var currentRelayOptions = relayOptions.CurrentValue;
            if (overrideRecipients != null)
            {
                mode = Relay.RelayMode.Manual;
            }

            // Etap 10b (ADR-012, ADR-028): twarda blokada przed czymkolwiek innym. Bez jawnej zgody administratora
            // nic nie wychodzi na zewnątrz. Brak serwera w ustawieniach blokuje tylko reguły bez własnego serwera (ADR-048).
            string blockedReason = currentRelayOptions.Enabled ? null : Relay.ExternalDeliveryDisabledException.DisabledMessage;
            if (blockedReason != null)
            {
                result.WasBlocked = true;
                result.BlockedReason = blockedReason;

                if (mode == Relay.RelayMode.Manual)
                {
                    log.Information("Relay blocked: external relay and delivery are disabled or not configured. MessageId: {messageId}, Manual: {manual}",
                        message.Id, true);
                }

                return result;
            }

            // ADR-048: o tym, co i dokąd wychodzi, decydują wyłącznie reguły administratora. Brak reguł = blokada.
            IReadOnlyList<Relay.RelayRuleSnapshot> rules = relayRuleProvider.GetEnabledRules();
            if (rules.Count == 0)
            {
                result.WasBlocked = true;
                result.BlockedReason = Relay.ExternalDeliveryDisabledException.NoRulesMessage;
                log.Information("Relay blocked: no relay rules are defined. MessageId: {messageId}, Mode: {mode}", message.Id, mode);
                return result;
            }

            Relay.RelayMessageFacts facts = Relay.RelayMessageFacts.FromMessage(message);
            IEnumerable<string> candidates = overrideRecipients != null
                ? overrideRecipients.Select(r => r.Address)
                : GetRelayCandidateRecipients(message);

            List<Relay.RelayDecision> decisions = candidates
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .DistinctBy(c => c.Trim().ToLowerInvariant())
                .Select(c => Relay.RelayRuleEngine.Decide(rules, facts, c, mode))
                .ToList();
            result.Decisions = decisions;

            foreach (var decision in decisions)
            {
                log.Information("Relay rule decision. MessageId: {messageId}, Recipient: {recipient}, Mode: {mode}, Rule: {rule}, Action: {action}, Targets: {targets}",
                    message.Id, decision.Recipient, mode, decision.Rule?.Name ?? "(none)", decision.Rule?.Action.ToString() ?? "NO_MATCH", decision.Targets);
            }

            if (overrideRecipients != null)
            {
                // Ręczny relay na podane adresy: każdy adres musi być dozwolony regułą FORWARD.
                var denied = decisions.Where(d => d.Rule?.Action != DbModel.RelayRuleAction.FORWARD).Select(d => d.Recipient).ToList();
                if (denied.Count > 0)
                {
                    result.WasBlocked = true;
                    result.BlockedReason = Relay.ExternalDeliveryDisabledException.NotAllowedByRules(denied);
                    return result;
                }
            }

            // Adres docelowy + serwer z reguły (null = serwer z ustawień relay), bez duplikatów.
            var deliveries = decisions
                .SelectMany(d => d.Targets.Select(t => (Address: t, Server: d.Server)))
                .DistinctBy(x => (x.Address.ToLowerInvariant(), x.Server))
                .ToList();

            if (deliveries.Count == 0 && mode == Relay.RelayMode.Manual)
            {
                result.WasBlocked = true;
                result.BlockedReason = Relay.ExternalDeliveryDisabledException.NotAllowedByRules(decisions.Select(d => d.Recipient).ToList());
                return result;
            }

            if (deliveries.Any(x => x.Server == null))
            {
                if (mode == Relay.RelayMode.Manual)
                {
                    result.WasBlocked = true;
                    result.BlockedReason = Relay.ExternalDeliveryDisabledException.NotConfiguredMessage;
                    return result;
                }

                log.Warning("Relay skipped for {recipients}: the matching rule has no target server. MessageId: {messageId}",
                    deliveries.Where(x => x.Server == null).Select(x => x.Address).ToList(), message.Id);
                deliveries = deliveries.Where(x => x.Server != null).ToList();
            }

            foreach (var delivery in deliveries)
            {
                // S11-012: one address that cannot be parsed is an error of this recipient and must not stop the others.
                if (!MailboxAddress.TryParse(delivery.Address, out MailboxAddress recipient))
                {
                    log.Warning("Relay skipped for an invalid address. Recipient: {recipient}, MessageId: {messageId}", delivery.Address, message.Id);
                    result.Exceptions[new MailboxAddress(delivery.Address, string.Empty)] = new FormatException("The recipient address is not valid.");
                    continue;
                }

                try
                {
                    RelayOptions effectiveOptions = EffectiveRelayOptions(currentRelayOptions, delivery.Server);
                    log.Information("Relaying message. Recipient: {recipient}, MessageId: {messageId}, RelayServer: {relayServer}:{relayPort}",
                        recipient.Address, message.Id, effectiveOptions.SmtpServer, effectiveOptions.SmtpPort);

                    EnsureNotOwnListener(effectiveOptions);
                    using SmtpClient relaySmtpClient = relaySmtpClientFactory(effectiveOptions);

                    if (relaySmtpClient == null)
                    {
                        throw new ApplicationException("Relay server options are incomplete.");
                    }

                    var apiMsg = new ApiModel.Message(message);
                    MimeMessage newEmail = apiMsg.MimeMessage;
                    
                    // Determine the sender address - use custom if configured, otherwise use original
                    string ruleSenderAddress = delivery.Server?.SenderAddress;
                    bool hasCustomSenderAddress = !string.IsNullOrEmpty(ruleSenderAddress);
                    MailboxAddress sender;
                    if (hasCustomSenderAddress)
                    {
                        sender = MailboxAddress.Parse(ruleSenderAddress);
                    }
                    else if (message.From is "" or "<>")
                    {
                        // S11-012: a bounce (MAIL FROM:<>) keeps its null sender, so that it cannot cause another bounce (RFC 5321, 4.5.5).
                        sender = new MailboxAddress(null, string.Empty);
                    }
                    else if (!MailboxAddress.TryParse(apiMsg.From, out sender))
                    {
                        // no usable From header (missing, or more than one author): the envelope sender
                        sender = MailboxAddress.Parse(message.From);
                    }
                    
                    // Update the From header if a custom sender address is configured
                    // This is required for SMTP servers like AWS SES that validate the From header matches the envelope sender
                    if (hasCustomSenderAddress)
                    {
                        newEmail.From.Clear();
                        newEmail.From.Add(sender);
                    }
                    
                    relaySmtpClient.Send(new MailKit.SendRequest(newEmail, sender, new[] { recipient }));
                    result.RelayRecipients.Add(new RelayRecipientResult() { Email = recipient.Address, RelayDate = DateTime.UtcNow });
                    relaySmtpClient.Disconnect(true);
                }
                catch (Exception e)
                {
                    log.Error(e, "Failed to relay message. Recipient: {recipient}, MessageId: {messageId}, Exception: {exceptionType}", 
                        recipient.Address, message.Id, e.GetType().Name);
                    result.Exceptions[recipient] = e;
                }
            }

            return result;
        }

        /// <summary>
        /// ADR-090: ustawienia połączenia dla serwera z reguły: host, port, TLS oraz login i hasło tej reguły
        /// (bez loginu połączenie jest bez uwierzytelnienia).
        /// </summary>
        internal static RelayOptions EffectiveRelayOptions(RelayOptions current, Relay.RelayTargetServer server) =>
            server == null
                ? current
                : current with { SmtpServer = server.Host, SmtpPort = server.Port, TlsMode = server.TlsMode, Login = server.Login ?? "", Password = server.Password ?? "" };

        /// <summary>
        /// ADR-048: odbiorcy z koperty dostarczeni do tej kopii wiadomości (bez duplikatów przy kilku mailboxach);
        /// dla starszych wiadomości bez wierszy odbiorców lista z kolumny tekstowej.
        /// </summary>
        private static IEnumerable<string> GetRelayCandidateRecipients(Message message)
        {
            var delivered = message.Recipients?.Where(r => r.IsDelivered).Select(r => r.Address).ToList();
            if (delivered is { Count: > 0 })
            {
                return delivered;
            }

            return Acl.MessageAclDataBuilder.SplitLegacyAddressList(message.DeliveredTo ?? message.To);
        }

        private List<Guid> GetMessageIdsToTrim(FakeSmtpDbContext dbContext, Mailbox mailbox)
        {
            // Etap 14 (ADR-034): 0 = bez limitu (upstream: Skip(0) usuwało wszystkie wiadomości).
            if (serverOptions.CurrentValue.NumberOfMessagesToKeep <= 0)
            {
                return new List<Guid>();
            }

            return dbContext.Messages
                .Where(m => m.Mailbox == mailbox)
                .OrderByDescending(m => m.ReceivedDate)
                .Skip(serverOptions.CurrentValue.NumberOfMessagesToKeep)
                .Select(m => m.Id)
                .ToList();
        }

        private void TrimMessages(FakeSmtpDbContext dbContext, IEnumerable<Mailbox> mailboxes)
        {
            if (serverOptions.CurrentValue.NumberOfMessagesToKeep <= 0)
            {
                return;
            }

            foreach (var mailbox in mailboxes)
            {
                retentionStatus?.AddCountTrimmed(dbContext.Messages
                    .Where(m => m.Mailbox == mailbox)
                    .OrderByDescending(m => m.ReceivedDate)
                    .Skip(serverOptions.CurrentValue.NumberOfMessagesToKeep)
                    .ExecuteDelete());
            }
        }

        private void TrimSessions(FakeSmtpDbContext dbContext)
        {
            dbContext.Sessions.RemoveRange(dbContext.Sessions.Where(s => s.EndDate.HasValue).OrderByDescending(m => m.EndDate)
                .Skip(serverOptions.CurrentValue.NumberOfSessionsToKeep));
        }


        private readonly ITaskQueue taskQueue;
        private readonly Retention.RetentionStatus retentionStatus;
        private readonly ListenerManager listeners;
        private readonly Func<RelayOptions, SmtpClient> relaySmtpClientFactory;
        private readonly Relay.IRelayRuleProvider relayRuleProvider;
        private readonly INotificationsSender notificationsHub;
        private readonly IServiceScopeFactory serviceScopeFactory;
        private Settings.ServerOptions lastStartOptions;
        private int messagesDeliveredToStdoutCount = 0;
        private readonly object stdoutLock = new object();

        public Exception Exception { get; private set; }

        public bool IsRunning => this.listeners.IsAnyRunning(ListenerProtocol.SMTP);

        public IPEndPoint[] ListeningEndpoints => this.listeners.GetEndpoints(ListenerProtocol.SMTP);

        public void TryStart()
        {
            try
            {
                this.Exception = null;
                this.lastStartOptions = this.serverOptions.CurrentValue with { };

                DoCleanup();

                // Etap 11a: listener domyślny + włączone listenery z bazy; błąd jednego nie blokuje pozostałych.
                this.listeners.StartProtocol(ListenerProtocol.SMTP);
                Exception defaultError = this.listeners.GetLastException(DefaultListeners.SmtpId);
                if (defaultError != null)
                {
                    throw defaultError;
                }

                var defaultEndpoints = (this.listeners.GetStateAsync(DefaultListeners.SmtpId).GetAwaiter().GetResult()?.ListeningEndpoints) ?? [];
                foreach (var l in this.ListeningEndpoints.Where(ep => defaultEndpoints.Contains(ep.ToString())))
                {
                    log.Information("SMTP Server is listening on port {smtpPortNumber} ({address}) with TLS mode ({tlsMode}).",
                        l.Port, l.Address, this.lastStartOptions.TlsMode);
                }

                // ADR-048: dawne ustawienia auto-relay nie są już używane; o przekazywaniu decydują reguły relay.
                var legacyRelay = relayOptions.CurrentValue;
                if (legacyRelay.AutomaticEmails.Any(e => !string.IsNullOrWhiteSpace(e)) || !string.IsNullOrWhiteSpace(legacyRelay.AutomaticRelayExpression))
                {
                    log.Warning("RelayOptions AutomaticEmails / AutomaticRelayExpression are set but IGNORED. Automatic relay is controlled only by relay rules (Relay rules tab, ADR-048).");
                }

                log.Information("Keeping last {messagesToKeep} messages per mailbox and {sessionsToKeep} sessions.",
                    serverOptions.CurrentValue.NumberOfMessagesToKeep, serverOptions.CurrentValue.NumberOfSessionsToKeep);
            }
            catch (Exception e)
            {
                log.Fatal(e, "SMTP server failed to start. TlsMode: {tlsMode}, Port: {port}, AllowRemoteConnections: {allowRemote}, Exception: {exceptionType}", 
                    this.lastStartOptions?.TlsMode, this.lastStartOptions?.Port, this.lastStartOptions?.AllowRemoteConnections, e.GetType().Name);
                this.Exception = e;
            }
            finally
            {
                this.notificationsHub.OnServerChanged().Wait();
            }
        }

        Task IHostedService.StartAsync(CancellationToken cancellationToken)
        {
            this.TryStart();
            return Task.CompletedTask;
        }

        Task IHostedService.StopAsync(CancellationToken cancellationToken)
        {
            this.Stop();
            return Task.CompletedTask;
        }

        public void Send(IDictionary<string, string> headers, string[] to, string[] cc, string from, string[] envelopeRecipients, string subject, string bodyHtml, IEnumerable<AttachmentInfo> attachments = null)
        {
            RelayOptions currentRelayOptions = this.relayOptions.CurrentValue;
            var byServer = PlanManualSend(currentRelayOptions, from, Array.Empty<string>(), envelopeRecipients);

            // Jedna wysyłka na serwer docelowy (odbiorcy z reguł bez własnego serwera idą przez serwer z ustawień).
            if (byServer.Count > 1)
            {
                foreach (var group in byServer)
                {
                    SendVia(EffectiveRelayOptions(currentRelayOptions, group.Key), headers, to, cc, from,
                        group.SelectMany(d => d.Targets).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), subject, bodyHtml, attachments);
                }

                return;
            }

            SendVia(EffectiveRelayOptions(currentRelayOptions, byServer[0].Key), headers, to, cc, from,
                envelopeRecipients, subject, bodyHtml, attachments);
        }

        /// <summary>
        /// ADR-049: wysyłka gotowej wiadomości MIME (surowy EML z API) bez zmiany treści. Te same bramki co
        /// <see cref="Send"/>: zgoda na relay, co najmniej jedna reguła i reguła FORWARD (MANUAL/BOTH) dla każdego
        /// adresu z koperty. Dodatkowo każdy nadawca z nagłówków From i Sender musi sam przejść reguły, żeby
        /// nagłówek nie pozwalał wysłać czegoś, czego nie dopuszcza nadawca z koperty, i odwrotnie.
        /// </summary>
        public void SendRaw(MimeMessage message, string envelopeFrom, string[] envelopeRecipients)
        {
            ArgumentNullException.ThrowIfNull(message);
            RelayOptions currentRelayOptions = this.relayOptions.CurrentValue;
            var headerSenders = message.From.Mailboxes
                .Concat(message.Sender != null ? new[] { message.Sender } : Array.Empty<MailboxAddress>())
                .Select(m => m.Address)
                .ToList();
            var byServer = PlanManualSend(currentRelayOptions, envelopeFrom, headerSenders, envelopeRecipients);

            if (string.IsNullOrEmpty(message.MessageId))
            {
                message.MessageId = $"<{Guid.NewGuid()}@{this.serverOptions.CurrentValue.HostName}>";
            }

            foreach (var group in byServer)
            {
                RelayOptions groupOptions = EffectiveRelayOptions(currentRelayOptions, group.Key);
                EnsureNotOwnListener(groupOptions);
                using var relaySmtpClient = this.relaySmtpClientFactory(groupOptions)
                    ?? throw new InvalidOperationException("Relay SMTP server must be configued to send messages.");
                string[] targets = group.SelectMany(d => d.Targets).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

                // MailKit nie wysyła nagłówka Bcc (ukryte nagłówki przy formatowaniu wiadomości).
                relaySmtpClient.Send(new MailKit.SendRequest(message, MailboxAddress.Parse(envelopeFrom), targets.Select(t => MailboxAddress.Parse(t))));
            }
        }

        /// <summary>
        /// Bramki ręcznej wysyłki (ADR-012, ADR-028, ADR-048): relay włączony, są reguły, każdy adres z koperty
        /// dopuszcza reguła FORWARD. <paramref name="additionalSenders"/> (ADR-049, surowy EML) są sprawdzane
        /// osobno i każdy musi dostać FORWARD; routing wyznacza nadawca z koperty.
        /// </summary>
        private List<IGrouping<Relay.RelayTargetServer, Relay.RelayDecision>> PlanManualSend(RelayOptions currentRelayOptions, string from,
            IReadOnlyCollection<string> additionalSenders, string[] envelopeRecipients)
        {
            // Etap 10b (ADR-012, ADR-028): odpowiedź i nowa wiadomość to też dostarczenie na zewnątrz.
            if (!currentRelayOptions.Enabled)
            {
                log.Information("Send blocked: external relay and delivery are disabled.");
                throw new Relay.ExternalDeliveryDisabledException(Relay.ExternalDeliveryDisabledException.DisabledMessage);
            }

            // ADR-048: każdy adres z koperty musi być dozwolony regułą FORWARD (zakres MANUAL albo BOTH).
            IReadOnlyList<Relay.RelayRuleSnapshot> rules = relayRuleProvider.GetEnabledRules();
            if (rules.Count == 0)
            {
                log.Information("Send blocked: no relay rules are defined.");
                throw new Relay.ExternalDeliveryDisabledException(Relay.ExternalDeliveryDisabledException.NoRulesMessage);
            }

            Relay.RelayMessageFacts composedFacts = Relay.RelayMessageFacts.ForComposedMessage(from);
            var sendDecisions = (envelopeRecipients ?? Array.Empty<string>())
                .Select(r => Relay.RelayRuleEngine.Decide(rules, composedFacts, r, Relay.RelayMode.Manual))
                .ToList();
            var deniedRecipients = sendDecisions.Where(d => d.Rule?.Action != DbModel.RelayRuleAction.FORWARD || !d.IsAllowed).Select(d => d.Recipient).ToList();

            foreach (string sender in (additionalSenders ?? Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                Relay.RelayMessageFacts senderFacts = Relay.RelayMessageFacts.ForComposedMessage(sender);
                foreach (string recipient in envelopeRecipients ?? Array.Empty<string>())
                {
                    var decision = Relay.RelayRuleEngine.Decide(rules, senderFacts, recipient, Relay.RelayMode.Manual);
                    if ((decision.Rule?.Action != DbModel.RelayRuleAction.FORWARD || !decision.IsAllowed) && !deniedRecipients.Contains(recipient))
                    {
                        deniedRecipients.Add(recipient);
                    }
                }
            }

            if (deniedRecipients.Count > 0 || sendDecisions.Count == 0)
            {
                log.Information("Send blocked by relay rules. Recipients: {recipients}", deniedRecipients);
                throw new Relay.ExternalDeliveryDisabledException(Relay.ExternalDeliveryDisabledException.NotAllowedByRules(deniedRecipients));
            }

            if (sendDecisions.Any(d => d.Server == null))
            {
                log.Information("Send blocked: a matching rule has no target server.");
                throw new Relay.ExternalDeliveryDisabledException(Relay.ExternalDeliveryDisabledException.NotConfiguredMessage);
            }

            return sendDecisions.GroupBy(d => d.Server).ToList();
        }

        private void SendVia(RelayOptions effectiveOptions, IDictionary<string, string> headers, string[] to, string[] cc, string from, string[] envelopeRecipients, string subject, string bodyHtml, IEnumerable<AttachmentInfo> attachments)
        {
            MailboxAddress sender = MailboxAddress.Parse(from);

            // S11-012: the same check as for automatic and raw relay, and the connection is closed afterwards.
            EnsureNotOwnListener(effectiveOptions);
            using var relaySmtpClient = this.relaySmtpClientFactory(effectiveOptions);

            if (relaySmtpClient == null)
            {
                throw new InvalidOperationException("Relay SMTP server must be configued to send messages.");
            }

            MimeMessage message = new MimeMessage();
            message.Subject = subject;
            message.MessageId = $"<{Guid.NewGuid()}@{this.serverOptions.CurrentValue.HostName}>";
            BodyBuilder bodyBuilder = new BodyBuilder();
            bodyBuilder.HtmlBody = bodyHtml;
            
            // Add attachments if provided
            if (attachments != null)
            {
                foreach (var attachment in attachments)
                {
                    // The rules can split one message between several servers, so every message reads the attachment from its start.
                    if (attachment.Content.CanSeek)
                    {
                        attachment.Content.Position = 0;
                    }

                    bodyBuilder.Attachments.Add(attachment.FileName, attachment.Content, ContentType.Parse(attachment.ContentType));
                }
            }
            
            message.Body = bodyBuilder.ToMessageBody();
            foreach (var kvp in headers)
            {
                message.Headers.Add(kvp.Key, kvp.Value);
            }

            message.From.Add(InternetAddress.Parse(from));

            foreach (var toItem in to)
            {
                message.To.Add(InternetAddress.Parse(toItem));
            }

            foreach (var toItem in cc)
            {
                message.Cc.Add(InternetAddress.Parse(toItem));
            }

            relaySmtpClient.Send(new MailKit.SendRequest(message, sender, envelopeRecipients.Select(t => MailboxAddress.Parse(t))));
            relaySmtpClient.Disconnect(true);
        }
    }
}