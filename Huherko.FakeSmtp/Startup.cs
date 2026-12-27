using Microsoft.AspNetCore.Authentication;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Hubs;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Identity;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.SpaServices;
using MailKit.Net.Smtp;
using Microsoft.AspNetCore.Rewrite;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.Service;
using Serilog;
using System.Linq;
using System.Net.Security;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Huherko.FakeSmtp.Server.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authentication.Cookies;
using System.Reflection;

namespace Huherko.FakeSmtp
{
    public class Startup
    {
        private const string InMemoryDbConnString = "Data Source=file:cachedb?mode=memory&cache=shared";
        private SqliteConnection keepAliveConnection;

        public Startup(IConfiguration configuration)
        {
            Configuration = configuration;
        }

        public IConfiguration Configuration { get; }

        /// <summary>
        /// Validates that the database version is compatible with the current application version.
        /// Throws an exception if the database has migrations that are newer than what this application knows about.
        /// </summary>
        /// <param name="context">The database context to check</param>
        private static void ValidateDatabaseVersionCompatibility(FakeSmtpDbContext context)
        {
            // Skip check for in-memory databases as they're always created fresh
            if (context.Database.IsInMemory())
            {
                return;
            }

            // Get all migrations that have been applied to the database
            var appliedMigrations = context.Database.GetAppliedMigrations().ToList();

            // Get all migrations available in the current application
            var availableMigrations = context.Database.GetMigrations().ToList();

            // Find any applied migrations that are not available in the current code
            var unknownMigrations = appliedMigrations.Except(availableMigrations).ToList();

            if (unknownMigrations.Any())
            {
                var unknownMigrationsList = string.Join(", ", unknownMigrations);
                throw new InvalidOperationException(
                    $"Database version mismatch detected. The database contains migrations that are not recognized by this version of Huherko FakeSMTP: {unknownMigrationsList}. " +
                    "This usually happens when you're running an older version of Huherko FakeSMTP against a database that was upgraded by a newer version. " +
                    "To resolve this issue: " +
                    "1. Upgrade to a newer version of Huherko FakeSMTP that supports these migrations, or " +
                    "2. If you want to use this version and don't need to preserve existing data, delete the database file and restart Huherko FakeSMTP to create a new one.");
            }
        }

        internal static void EnsureImapStateInitialized(FakeSmtpDbContext context)
        {
            var imapState = context.ImapState.SingleOrDefault();
            if (imapState == null)
            {
                imapState = new ImapState
                {
                    Id = Guid.Empty,
                    LastUid = 0
                };
                context.ImapState.Add(imapState);
                context.SaveChanges();
            }

            var maxImapUid = context.Messages.Any() ? context.Messages.Max(message => message.ImapUid) : 0;
            if (maxImapUid > imapState.LastUid)
            {
                Log.Logger.Information("Fixing ImapState.LastUid from {oldValue} to {newValue} based on existing messages",
                    imapState.LastUid, maxImapUid);
                imapState.LastUid = maxImapUid;
                context.SaveChanges();
            }

            var messagesWithInvalidUid = context.Messages.Where(message => message.ImapUid < 1).ToList();
            if (messagesWithInvalidUid.Any())
            {
                Log.Logger.Warning("Found {count} messages with invalid ImapUid (<= 0). Reassigning UIDs.",
                    messagesWithInvalidUid.Count);

                foreach (var message in messagesWithInvalidUid.OrderBy(message => message.ReceivedDate))
                {
                    imapState.LastUid++;
                    message.ImapUid = imapState.LastUid;
                    Log.Logger.Information("Reassigned message {messageId} to ImapUid {imapUid}",
                        message.Id, message.ImapUid);
                }

                context.SaveChanges();
            }
        }

        // This method gets called by the runtime. Use this method to add services to the container.
        public void ConfigureServices(IServiceCollection services)
        {
            services.AddOpenApiDocument(config =>
            {
                config.DocumentName = "v1";
                config.Title = ProductBranding.ProductName;
                config.Version = "v1";
                config.PostProcess = d =>
                {
                    //Remove the JSON content type from the actions where it is not supported.
                    NSwag.OpenApiOperationDescription sendOp = d.Operations.FirstOrDefault(o => o.Path.EndsWith("/send") || o.Path.EndsWith("/reply"));
                    sendOp.Operation.RequestBody.Content.Remove("application/json");

                };
            });

            services.Configure<ServerOptions>(Configuration.GetSection("ServerOptions"));
            services.Configure<RelayOptions>(Configuration.GetSection("RelayOptions"));
            services.Configure<ClientOptions>(Configuration.GetSection("ClientOptions"));
            services.Configure<DesktopOptions>(Configuration.GetSection("DesktopOptions"));

            ServerOptions serverOptions = Configuration.GetSection("ServerOptions").Get<ServerOptions>();

            services.AddDbContext<FakeSmtpDbContext>(opt =>
                    {
                        if (string.IsNullOrEmpty(serverOptions.Database))
                        {
                            Log.Logger.Information("Using in-memory database for message storage");

                            //Must be held open to keep the memory DB alive
                            keepAliveConnection = new SqliteConnection(InMemoryDbConnString);
                            keepAliveConnection.Open();
                            opt.UseSqlite(InMemoryDbConnString);
                        }
                        else
                        {
                            var dbLocation = Path.GetFullPath(serverOptions.Database);
                            if (serverOptions.RecreateDb && File.Exists(dbLocation))
                            {
                                Log.Logger.Information("Recreating database. Location: {dbLocation}", dbLocation);
                                File.Delete(dbLocation);
                            }

                            Log.Logger.Information("Using SQLite database. Location: {dbLocation}, FileExists: {fileExists}", 
                                dbLocation, File.Exists(dbLocation));

                            opt.UseSqlite($"Data Source={dbLocation}");
                        }

                        // SQLite changes a table by building it again, which needs foreign keys switched off outside a transaction. EF writes a
                        // warning for each such step of the published migrations at every first start, and nobody can act on it.
                        opt.ConfigureWarnings(w => w.Log((RelationalEventId.NonTransactionalMigrationOperationWarning, LogLevel.Debug)));



                        using var context = new FakeSmtpDbContext((DbContextOptions<FakeSmtpDbContext>)opt.Options);

                        // Validate database version compatibility before attempting any operations
                        ValidateDatabaseVersionCompatibility(context);

                        if (string.IsNullOrEmpty(serverOptions.Database))
                        {
                            context.Database.Migrate();
                            context.SaveChanges();
                        }
                        else
                        {

                            var pendingMigrations = context.Database.GetPendingMigrations();
                            if (pendingMigrations.Any())
                            {
                                Log.Logger.Information("Applying database migrations. MigrationCount: {count}, Migrations: {migrations}", 
                                    pendingMigrations.Count(), string.Join(", ", pendingMigrations));
                                context.Database.Migrate();
                                context.SaveChanges();
                                Log.Logger.Information("Database migrations completed successfully");
                            }
                        }

                        EnsureImapStateInitialized(context);

                        //For message before delivered to was added, assume all recipients.
                        context.Messages.Where(m => m.DeliveredTo == null).ExecuteUpdate(u => u.SetProperty(m => m.DeliveredTo, m => m.To));

                        // Populate MIME metadata for existing messages synchronously during startup
                        Data.MimeMetadataBackfill.Run(context);

                        // Etap 5a: pola ACL dla wiadomości sprzed migracji AddMessageAclFields (ADR-021).
                        Server.Acl.MessageAclBackfillService.Run(context);

                        // O1 (ADR-037): adresy nagłówków To/Cc dla wiadomości sprzed migracji AddRecipientVisibility.
                        Server.Acl.HeaderRecipientsBackfill.Run(context);

                        // ADR-091: size of the Bcc headers of messages stored before the migration AddHiddenHeaderLength.
                        Server.Acl.HiddenRecipientHeaders.Backfill(context);

                        // ADR-090: dawny globalny serwer relay -> reguły relay bez własnego serwera.
                        Server.Relay.LegacyRelayServerMigration.Run(context, Configuration.GetSection("RelayOptions").Get<RelayOptions>());

                        // The database exists now, so from here on it is only opened, never created. When the data directory disappears for a
                        // moment (disconnected disk or share), a new empty file would take its place, and SQLite deletes the write-ahead log
                        // next to an empty database: after the directory came back, that was the log of the real one with the latest data.
                        if (!string.IsNullOrEmpty(serverOptions.Database))
                        {
                            opt.UseSqlite($"Data Source={Path.GetFullPath(serverOptions.Database)};Mode=ReadWrite");
                        }


                    }, ServiceLifetime.Scoped, ServiceLifetime.Singleton);


            // Etap 11a (ADR-030): listenery (domyślne z ServerOptions + dodatkowe z bazy) i ich walidacja.
            services.AddSingleton<Server.Listeners.ILocalAddressProvider, Server.Listeners.LocalAddressProvider>();
            services.AddSingleton<Server.Http.ApiRateLimiter>(); // S8-005
            services.AddSingleton<Server.Listeners.ListenerValidator>();
            services.AddSingleton<Server.Listeners.IListenerStore, Server.Listeners.EfListenerStore>();
            services.AddSingleton<Server.Listeners.ListenerManager>();
            services.AddSingleton<Server.Relay.IRelayRuleProvider, Server.Relay.EfRelayRuleProvider>(); // ADR-048
            services.AddScoped<Server.Relay.IRelayRuleAdministrationService, Server.Relay.RelayRuleAdministrationService>(); // ADR-048
            services.AddSingleton<IFakeSmtpServer, FakeSmtpServer>();
            services.AddSingleton<ImapServer>();
            services.AddSingleton<Huherko.FakeSmtp.Server.Pop3.Pop3Server>();
            services.AddScoped<IMessagesRepository, MessagesRepository>();
            services.AddScoped<IHostingEnvironmentHelper, HostingEnvironmentHelper>();
            services.AddSingleton<ITaskQueue, TaskQueue>();
            services.AddSingleton<ScriptingHost>();
            services.AddScoped<MimeProcessingService>();
            services.AddSingleton(Program.ServerLogService);
            // ADR-093: started before the mail servers and stopped after them, so their first and last events are in the files.
            services.AddSingleton<Huherko.FakeSmtp.Server.FileLog.FileLogService>();
            services.AddSingleton<Huherko.FakeSmtp.Server.FileLog.IFileLog>(sp => sp.GetRequiredService<Huherko.FakeSmtp.Server.FileLog.FileLogService>());
            services.AddHostedService(sp => sp.GetRequiredService<Huherko.FakeSmtp.Server.FileLog.FileLogService>());

            // Etap 3b: hasła i bootstrap pierwszego administratora (ADR-004).
            services.AddSingleton<IAppPasswordHasher, AppPasswordHasher>();
            services.AddSingleton<IPasswordPolicy, PasswordPolicy>();
            services.AddSingleton<IBootstrapTokenStore>(_ => new BootstrapTokenStore(
                Path.Join(Directory.GetCurrentDirectory(), BootstrapTokenStore.DefaultFileName)));
            services.AddSingleton<IInitialAdminPasswordFile>(sp => new InitialAdminPasswordFile( // ADR-097
                Path.Join(Directory.GetCurrentDirectory(), InitialAdminPasswordFile.DefaultFileName), sp.GetRequiredService<IAppPasswordHasher>()));
            services.AddScoped<IAdminBootstrapService, AdminBootstrapService>();
            services.AddScoped<IAdminRecoveryService, AdminRecoveryService>(); // O7 (ADR-039)
            services.AddHostedService<BootstrapTokenInitializer>();
            services.AddAntiforgery(o =>
            {
                o.Cookie.Name = "fakesmtp.antiforgery";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Strict;
                // Etap 3c: SPA odsyła token w nagłówku (formularz /setup nadal polem formularza).
                o.HeaderName = AppAuth.AntiforgeryHeaderName;
            });

            // Etap 3c: logowanie Web UI cookie i polityki ról (ADR-003, ADR-019).
            services.AddSingleton(new LoginLockoutOptions());
            services.AddSingleton(TimeProvider.System);
            services.AddScoped<IAccountService, AccountService>();
            // Etap 4: zarządzanie użytkownikami przez administratora (ADR-020).
            services.AddScoped<IUserAdministrationService, UserAdministrationService>();
            services.AddScoped<IUserGroupAdministrationService, UserGroupAdministrationService>(); // ADR-053
            services.AddScoped<Server.Mail.IUserFolderService, Server.Mail.UserFolderService>(); // ADR-058
            services.AddScoped<Server.MailRules.IUserMailRuleService, Server.MailRules.UserMailRuleService>(); // ADR-060
            services.AddScoped<Server.Transfer.IMessageImportService, Server.Transfer.MessageImportService>(); // ADR-061
            services.AddScoped<Server.Transfer.IMessageShareService, Server.Transfer.MessageShareService>(); // ADR-090
            services.AddScoped<Server.Transfer.IMessageExportService, Server.Transfer.MessageExportService>();
            services.AddScoped<Huherko.FakeSmtp.Server.Acl.IAclObjectAdministrationService, Huherko.FakeSmtp.Server.Acl.AclObjectAdministrationService>(); // ADR-055
            services.AddScoped<Huherko.FakeSmtp.Server.Acl.IMessageAccessService, Huherko.FakeSmtp.Server.Acl.MessageAccessService>();
            services.AddScoped<Huherko.FakeSmtp.Server.Acl.IAccessRuleAdministrationService, Huherko.FakeSmtp.Server.Acl.AccessRuleAdministrationService>();
            services.AddScoped<AppCookieEvents>();
            services.AddScoped<IWebSessionService, WebSessionService>(); // O8 (ADR-038)
            services.AddSingleton<PasskeyCeremonyStore>(); // ADR-076
            services.AddScoped<IPasskeyService, PasskeyService>();
            services.AddSingleton<Huherko.FakeSmtp.Server.Entra.IEntraOidcClient, Huherko.FakeSmtp.Server.Entra.EntraOidcClient>(); // ADR-063
            services.AddScoped<Huherko.FakeSmtp.Server.Entra.IEntraSignInService, Huherko.FakeSmtp.Server.Entra.EntraSignInService>();
            services.AddSingleton<Huherko.FakeSmtp.Server.Entra.IEntraAppRegistrationClient, Huherko.FakeSmtp.Server.Entra.EntraAppRegistrationClient>(); // ADR-100
            services.AddSingleton<Huherko.FakeSmtp.Server.Entra.EntraSetupFlowStore>();
            services.AddScoped<Huherko.FakeSmtp.Server.Entra.IEntraSetupService, Huherko.FakeSmtp.Server.Entra.EntraSetupService>();
            // ADR-064: eksport wiadomości jako zadania w tle.
            services.AddSingleton<Huherko.FakeSmtp.Server.Export.ExportQueue>();
            services.AddSingleton(sp =>
            {
                using var scope = sp.CreateScope();
                string settingsFile = scope.ServiceProvider.GetRequiredService<IHostingEnvironmentHelper>().GetEditableSettingsFilePath();
                string dataDir = string.IsNullOrEmpty(settingsFile) ? System.IO.Path.GetTempPath() : System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(settingsFile));
                return new Huherko.FakeSmtp.Server.Export.ExportFileStore(System.IO.Path.Combine(dataDir, "exports"));
            });
            services.AddScoped<Huherko.FakeSmtp.Server.Export.IExportJobService, Huherko.FakeSmtp.Server.Export.ExportJobService>();
            services.AddScoped<Huherko.FakeSmtp.Server.Export.ExportRunner>();
            services.AddHostedService<Huherko.FakeSmtp.Server.Export.ExportBackgroundService>();
            services.AddScoped<IApiTokenService, ApiTokenService>(); // O2 (ADR-042)
            // Etap 14 (ADR-033): audit log w bazie (append-only), zapis z własnym DbContext.
            services.AddHttpContextAccessor();
            services.AddSingleton<Huherko.FakeSmtp.Server.Audit.IAuditLog, Huherko.FakeSmtp.Server.Audit.AuditLog>();
            services.AddScoped<Huherko.FakeSmtp.Server.Audit.AuditReader>();
            services.AddScoped<Huherko.FakeSmtp.Server.Audit.MessageReadLogReader>();
            // Etap 14 (ADR-034): retencja wiadomości i audytu w tle oraz diagnostyka dla administratora.
            services.AddSingleton<Huherko.FakeSmtp.Server.Retention.RetentionStatus>();
            services.AddSingleton<Huherko.FakeSmtp.Server.Retention.RetentionRunner>();
            services.AddHostedService<Huherko.FakeSmtp.Server.Retention.RetentionBackgroundService>();
            services.AddScoped<Huherko.FakeSmtp.Server.Diagnostics.DiagnosticsService>();
            services.AddSingleton<Huherko.FakeSmtp.Server.Tls.ManagedTlsCertificateService>();
            services.AddSingleton<Huherko.FakeSmtp.Server.Branding.BrandingService>(); // ADR-071
            services.AddSingleton<Huherko.FakeSmtp.Server.Html.CspReportFile>(); // RA-009
            services.AddSingleton<Huherko.FakeSmtp.Server.Tls.WebHttpsCertificateProvider>();

            services.AddSingleton<Func<RelayOptions, SmtpClient>>(relayOptions =>
            {
                // Etap 10b (ADR-012): druga warstwa, fabryka nie łączy się z serwerem bez zgody administratora.
                if (relayOptions == null || !relayOptions.IsExternalDeliveryAllowed)
                {
                    return null;
                }

                SmtpClient result = new SmtpClient();
                // A slow or unreachable relay target must fail fast, not hang for MailKit's default 2 minutes.
                result.Timeout = 20_000;
#if NET5_0_OR_GREATER
                if (relayOptions.SslCipherSuitesPolicy.Length > 0)
                {
                    if (OperatingSystem.IsWindows())
                    {
                        // CipherSuitesPolicy nie jest obsługiwane na Windows (wcześniej kończyło się PlatformNotSupportedException).
                        Log.Logger.Warning("Ssl cipher suites policy is not supported on this platform");
                    }
                    else try
                    {
                        var suites = new List<TlsCipherSuite>(relayOptions.SslCipherSuitesPolicy.Length);
                        foreach (var suite in relayOptions.SslCipherSuitesPolicy)
                        {
                            suites.Add(Enum.Parse<TlsCipherSuite>(suite, true));
                        }

                        result.SslCipherSuitesPolicy = new CipherSuitesPolicy(suites.ToArray());
                    } catch (PlatformNotSupportedException e)
                    {
                        Log.Logger.Warning("Ssl cipher suites policy is not supported on this platform: {exception}", e);
                    }
                }
#endif
                result.CheckCertificateRevocation = relayOptions.CheckCertificateRevocation;
                result.Connect(relayOptions.SmtpServer, relayOptions.SmtpPort, relayOptions.TlsMode);

                if (!string.IsNullOrEmpty(relayOptions.Login))
                {
                    result.Authenticate(relayOptions.Login, relayOptions.Password);
                }

                return result;
            });


            services.AddSignalR();
            // Etap 6 (ADR-023): hub bez metod wywoływalnych przez klienta; wysyłka przez INotificationsSender (IHubContext).
            services.AddSingleton<ConnectedUsersRegistry>();
            services.AddSingleton<INotificationsSender, NotificationsSender>();
            services.AddHostedService<HubConnectionRevalidator>(); // R5-001: przerywa połączenia SignalR po utracie ważności sesji/roli/tokenu



            services.AddControllers(o =>
            {
                o.InputFormatters.Add(new HtmlBodyInputFormatter());
                o.Filters.Add<CookieAntiforgeryFilter>();
            });
            services.AddRequestLocalization(options => { options.SupportedCultures = CultureInfo.GetCultures(CultureTypes.AllCultures); });

            services.AddSpaStaticFiles(o => o.RootPath = "ClientApp");

            // Etap 3c: jedyny schemat Web to cookie oparte o AppUser (ADR-003, ADR-019). Upstreamowy Basic Auth
            // z hasłami plaintext z ServerOptions.Users i handler omijający autoryzację przy
            // WebAuthenticationRequired=false (UserValidationService) nie są już rejestrowane.
            // O2 (ADR-042): domyślny schemat AnyScheme kieruje żądanie z nagłówkiem Bearer do tokenów API, inne do cookie.
            services.AddAuthentication(AppAuth.AnyScheme)
                .AddPolicyScheme(AppAuth.AnyScheme, "Cookie or API token", o => o.ForwardDefaultSelector = AppAuth.SelectScheme)
                .AddScheme<AuthenticationSchemeOptions, ApiTokenAuthenticationHandler>(AppAuth.TokenScheme, null)
                .AddCookie(AppAuth.Scheme, o =>
                {
                    o.Cookie.Name = AppAuth.CookieName;
                    o.Cookie.HttpOnly = true;
                    o.Cookie.SameSite = SameSiteMode.Strict;
                    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                    o.Cookie.IsEssential = true;
                    o.ExpireTimeSpan = TimeSpan.FromHours(8);
                    o.SlidingExpiration = true;
                    o.EventsType = typeof(AppCookieEvents);
                });

            services.AddAuthorization(AppAuth.AddPolicies);
        }


        // This method gets called by the runtime. Use this method to configure the HTTP request pipeline.
        public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
        {
            ServerOptions serverOptions = Configuration.GetSection("ServerOptions").Get<ServerOptions>();

            // Wire up server log notifications
            var serverLogService = app.ApplicationServices.GetRequiredService<ServerLogService>();
            var notificationsHub = app.ApplicationServices.GetRequiredService<INotificationsSender>();
            serverLogService.LogReceived += async (sender, logEntry) =>
            {
                await notificationsHub.OnServerLogReceived(logEntry);
            };

            // ADR-052: przekierowanie HTTP -> HTTPS panelu (ustawienie ServerOptions:WebHttpsRedirect, zmiana działa od razu).
            var redirectOptions = app.ApplicationServices.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<ServerOptions>>();
            app.Use((context, next) =>
            {
                ServerOptions current = redirectOptions.CurrentValue;
                if (current.WebHttps && current.WebHttpsRedirect)
                {
                    string target = Huherko.FakeSmtp.Server.Tls.WebHttpsRedirect.BuildTarget(context.Request.Scheme, context.Request.Host,
                        context.Request.PathBase, context.Request.Path, context.Request.QueryString,
                        app.ServerFeatures.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()?.Addresses);
                    if (target != null)
                    {
                        context.Response.Headers.CacheControl = "no-store";
                        context.Response.Redirect(target, permanent: false, preserveMethod: true);
                        return System.Threading.Tasks.Task.CompletedTask;
                    }
                }

                return next(context);
            });

            // R5-002: hub SignalR tylko dla przeglądarki z tego samego pochodzenia (albo klienta bez nagłówków przeglądarki).
            app.Use((context, next) =>
            {
                if (Huherko.FakeSmtp.Hubs.HubOriginPolicy.AppliesTo(context.Request) && !Huherko.FakeSmtp.Hubs.HubOriginPolicy.IsAllowed(context.Request))
                {
                    context.Response.StatusCode = Microsoft.AspNetCore.Http.StatusCodes.Status403Forbidden;
                    return System.Threading.Tasks.Task.CompletedTask;
                }

                return next(context);
            });

            // Etap 10c (ADR-029): przeglądarka nie zgaduje typu żadnej odpowiedzi (treści wiadomości i części mają
            // typy deklarowane przez nadawcę, więc bez tego np. "image/png" z HTML w środku mógłby się wyrenderować).
            app.Use((context, next) =>
            {
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                Huherko.FakeSmtp.Server.Html.BaselineResponsePolicy.ApplyBaselineHeaders(context.Response);
                Huherko.FakeSmtp.Server.Html.BaselineResponsePolicy.ApplyCrossOriginHeaders(context);
                Huherko.FakeSmtp.Server.Html.PreviewFramePolicy.Apply(context);
                Huherko.FakeSmtp.Server.Html.PanelContentSecurityPolicy.Apply(context, redirectOptions.CurrentValue.ContentSecurityPolicyMode);
                Huherko.FakeSmtp.Server.Html.BaselineResponsePolicy.ApplyHsts(context, redirectOptions.CurrentValue.HstsMaxAgeSeconds);
                return next(context);
            });

            // ADR-084: odpowiedzi API (treści wiadomości, listy, uprawnienia) nie trafiają do żadnej pamięci podręcznej,
            // ani współdzielonej, ani przeglądarki. Cache-Control ustawione wprost przez akcję (np. no-store z
            // ResponseCache) zostaje bez zmian.
            app.Use((context, next) =>
            {
                if (context.Request.Path.StartsWithSegments("/api"))
                {
                    context.Response.OnStarting(() =>
                    {
                        if (!context.Response.Headers.ContainsKey("Cache-Control"))
                        {
                            context.Response.Headers.CacheControl = "no-store";
                        }

                        return System.Threading.Tasks.Task.CompletedTask;
                    });
                }

                return next(context);
            });

            app.UseRouting();

            Action<IApplicationBuilder> configure = subdir =>
            {
                // Etap 3c: statyczne pliki SPA (w tym strona logowania) są publiczne i obsługiwane przed
                // uwierzytelnianiem. Wszystko dalej (API, SignalR, Swagger) wymaga zalogowania przez FallbackPolicy.
                subdir.UseDefaultFiles();
                subdir.UseStaticFiles();
                subdir.UseSpaStaticFiles();
                subdir.UseRouting();
                subdir.UseAuthentication();
                subdir.UseMiddleware<Huherko.FakeSmtp.Server.Http.ApiRateLimitMiddleware>(); // S8-005
                subdir.UseMiddleware<Huherko.FakeSmtp.Server.Identity.ExternalApiAccessMiddleware>(); // ADR-083
                subdir.UseAuthorization();
                subdir.UseMiddleware<Huherko.FakeSmtp.Server.Identity.OpenApiAccessFilterMiddleware>(); // ADR-083
                subdir.UseOpenApi(c =>
                {
                    c.Path = "/api/{documentName}/swagger.json";
                });
                subdir.Use((context, next) => Huherko.FakeSmtp.Server.Html.ApiDocumentationPage.InvokeAsync(context, () => next(context), ProductBranding.ProductName + " API"));
                subdir.UseSwaggerUi(c =>
                {
                    c.Path = "/api";
                    c.DocumentPath = "/api/{documentName}/swagger.json";
                    c.DocumentTitle = ProductBranding.ProductName + " API";
                });
                if (env.IsDevelopment())
                {
                    subdir.UseDeveloperExceptionPage();
                }
                else
                {
                    // Security audit: no stack traces, paths or request details outside Development.
                    subdir.UseExceptionHandler(new ExceptionHandlerOptions
                    {
                        ExceptionHandler = Huherko.FakeSmtp.Server.Html.BaselineResponsePolicy.WriteGenericErrorAsync,
                        SuppressDiagnosticsCallback = handled => Huherko.FakeSmtp.Server.Html.BaselineResponsePolicy.IsMalformedFormKey(handled.Exception),
                    });
                }

                subdir.UseRequestLocalization();

                subdir.UseWebSockets();

                subdir.UseEndpoints(e =>
                {
                    e.MapHub<NotificationsHub>("/hubs/notifications");

                    subdir.Use(async (context, next) =>
                     {
                         try
                         {
                             await next(context);
                         }
                         catch (FileNotFoundException)
                         {
                             context.Response.StatusCode = 404;
                             await context.Response.WriteAsync("Not found."); // no file path in the response

                         }
                     });
                    e.MapControllers();

                });

#if DEBUG
                if (env.IsDevelopment())
                {
                    // Tryb deweloperski: wszystko, czego nie obsłużyły kontrolery, idzie do serwera Vite
                    // (uruchamianego w razie potrzeby przez ViteDevServer). Zastępuje porzucony VueCliMiddleware.
                    string clientAppPath = Path.Join(env.ContentRootPath, "ClientApp");
                    subdir.UseSpa(spa =>
                    {
                        spa.Options.SourcePath = clientAppPath;
                        spa.Options.DevServerPort = ViteDevServer.Port;
                        spa.UseProxyToSpaDevelopmentServer(() => ViteDevServer.EnsureStartedAsync(clientAppPath));
                    });
                }
#endif
            };

            if (!string.IsNullOrEmpty(serverOptions.BasePath) && serverOptions.BasePath != "/")
            {
                string basePathNoSlash = serverOptions.BasePath.TrimEnd('/');
                string redirectTarget = basePathNoSlash + "/";

                // Global middleware to redirect /fakesmtp to /fakesmtp/
                app.Use(async (context, next) =>
                {
                    if (context.Request.Path.Equals(basePathNoSlash, StringComparison.OrdinalIgnoreCase)
                        && !context.Request.Path.Value.EndsWith("/"))
                    {
                        var queryString = context.Request.QueryString.HasValue ? context.Request.QueryString.Value : "";
                        context.Response.Redirect(redirectTarget + queryString, true);
                        return;
                    }
                    else if (context.Request.Path.Value.Equals("/")
                        || context.Request.Path.Value == String.Empty)
                    {
                        var queryString = context.Request.QueryString.HasValue ? context.Request.QueryString.Value : "";
                        context.Response.Redirect(redirectTarget + queryString, true);
                        return;
                    }
                    await next();
                });

                app.Map(serverOptions.BasePath.TrimEnd('/'), configure);
            }
            else
            {
                configure(app);
            }
        }
    }
}