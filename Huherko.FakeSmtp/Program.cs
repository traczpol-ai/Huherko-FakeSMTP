using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using CommandLiners;
using CommandLiners.Options;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Builder.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;
using Mono.Options;
using Huherko.FakeSmtp.Controllers;
using Huherko.FakeSmtp.Data;
using Huherko.FakeSmtp.DbModel;
using Huherko.FakeSmtp.Server;
using Huherko.FakeSmtp.Server.Identity;
using Huherko.FakeSmtp.Server.Settings;
using Huherko.FakeSmtp.Service;
using Serilog;

namespace Huherko.FakeSmtp
{
    public class Program
    {
        public static bool IsService { get; private set; }

        private static ILogger _log;
        public static Service.ServerLogService ServerLogService { get; private set; }

        public const string Reset = "\u001b[0m";
        public const string Bold = "\u001b[1m";
        public const string White = "\u001b[37m";
        public const string Blue = "\u001b[34m";
        public const string Yellow = "\u001b[33m";

        /// <summary>
        /// Checks if the --delivertostdout flag is present in command line arguments
        /// </summary>
        private static bool IsDeliverToStdoutEnabled(IEnumerable<string> args)
        {
            // Etap 12: --deployment-info wypisuje JSON na stdout, więc logi też idą wtedy na stderr.
            return args.Any(a => a.StartsWith("--delivertostdout", StringComparison.OrdinalIgnoreCase)
                                 || a.Equals(Server.Deployment.DeploymentInfoCli.Arg, StringComparison.OrdinalIgnoreCase));
        }

        public static async Task Main(string[] args)
        {
            // Register encoding provider for legacy code pages (ISO-8859-8-i, ISO-8859-1, cp1252, etc.)
            // This must be done before any encoding operations occur
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

            // Re-enable UTF-7 encoding lookup by name for legacy email messages.
            // .NET 5+ marks UTF-7 as obsolete but the encoding is still accessible via Encoding.UTF7.
            // Some email clients encode headers/bodies as utf-7 and MimeKit resolves charsets by name,
            // so we register a provider that maps the utf-7 name to the built-in instance.
            System.Text.Encoding.RegisterProvider(new Utf7EncodingProvider());

            bool isHelpRequest = args.Any(a => a == "-h" || a == "--help" || a == "-?");

            if (!isHelpRequest && args.Contains("--install-service"))
            {
                SetupStaticLogger(args);
                _log = Log.ForContext<Program>();
                try
                {
                    if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    {
                        throw new PlatformNotSupportedException("Service installation is only supported on Windows.");
                    }

                    string exePath = Environment.ProcessPath
                        ?? throw new InvalidOperationException("Could not determine the path to the current executable.");

                    WindowsServiceManager.Install(exePath);
                    _log.Information("Service 'HuherkoFakeSMTP' installed successfully. Use 'sc.exe start HuherkoFakeSMTP' or the Services manager to start it.");
                }
                catch (Exception ex)
                {
                    _log.Fatal(ex.Message);
                    Environment.Exit(1);
                }
                finally
                {
                    Log.CloseAndFlush();
                }
                return;
            }

            if (!isHelpRequest && args.Contains("--uninstall-service"))
            {
                SetupStaticLogger(args);
                _log = Log.ForContext<Program>();
                try
                {
                    if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    {
                        throw new PlatformNotSupportedException("Service uninstallation is only supported on Windows.");
                    }

                    WindowsServiceManager.Uninstall();
                    _log.Information("Service 'HuherkoFakeSMTP' uninstalled successfully.");
                }
                catch (Exception ex)
                {
                    _log.Fatal(ex.Message);
                    Environment.Exit(1);
                }
                finally
                {
                    Log.CloseAndFlush();
                }
                return;
            }

            if (!isHelpRequest && args.Contains(Server.Deployment.DeploymentInfoCli.Arg))
            {
                try
                {
                    Environment.ExitCode = await RunDeploymentInfoAsync(args);
                }
                finally
                {
                    Log.CloseAndFlush();
                }
                return;
            }

            if (!isHelpRequest && args.Contains(AdminRecoveryCli.ResetAdminPasswordArg))
            {
                try
                {
                    Environment.ExitCode = await RunAdminCliAsync(args, recovery: true);
                }
                finally
                {
                    Log.CloseAndFlush();
                }
                return;
            }

            if (!isHelpRequest && args.Contains(AdminBootstrapCli.BootstrapAdminArg))
            {
                try
                {
                    Environment.ExitCode = await RunAdminCliAsync(args, recovery: false);
                }
                finally
                {
                    Log.CloseAndFlush();
                }
                return;
            }

            try
            {
                var host = await StartApp(args, false, null);

                if (host == null)
                {
                    Environment.Exit(1);
                }
                else
                {
                    // Check if we should run TUI mode
                    var cmdLineOptions = host.Services.GetRequiredService<CommandLineOptions>();
                    if (cmdLineOptions.UseTui)
                    {
                        var dataDir = DirectoryHelper.GetDataDir(cmdLineOptions);
                        var tuiApp = new Huherko.FakeSmtp.TUI.TerminalGuiApp(host, dataDir);
                        tuiApp.Run();
                    }
                    else
                    {
                        await host.WaitForShutdownAsync();
                    }
                }
                Log.Information("Exiting");
            }
            catch (CommandLineOptionsException ex)
            {
                if (ex.IsHelpRequest)
                {
                    Log.Information(ex.Message);
                }
                else
                {
                    Log.Fatal(ex.Message);
                    Environment.Exit(1);
                }
            }
            catch (Exception ex) when (ex is DatabaseFileException or SessionKeyCertificateException)
            {
                Log.Fatal(ex.Message);
                Environment.Exit(1);
            }
            catch (Exception ex)
            {
                Log.Fatal(ex, "A unhandled exception occurred.");
                Environment.Exit(1);
            }
            finally
            {
                Log.CloseAndFlush();
            }
        }

        public static async Task<IHost> StartApp(IEnumerable<string> args, bool isDesktopApp, Action<CommandLineOptions> fixedOptions)
        {
            SetupStaticLogger(args);
            _log = Log.ForContext<Program>();

            string version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion;

            // Check if delivertostdout is enabled - if so, splash screen goes to stderr to keep stdout clean for message content
            bool deliverToStdout = IsDeliverToStdoutEnabled(args);
            
            // Only use ANSI colors if the target output stream is not redirected
            bool useColors = deliverToStdout ? !Console.IsErrorRedirected : !Console.IsOutputRedirected;
            string blue = useColors ? Blue : "";
            string yellow = useColors ? Yellow : "";
            string bold = useColors ? Bold : "";
            string white = useColors ? White : "";
            string reset = useColors ? Reset : "";

            string[] envelope = [
        $"{blue}┌────────────.{reset}",
            $"{blue}|\\          / \\{reset}    {yellow}version {version}",
            $"{blue}| \\        /   \\{reset}   {yellow}https://github.com/traczpol-ai/Huherko-FakeSMTP",
            $"{blue}|  {bold}{white}Huherko FakeSMTP{reset}{blue}    /{reset}  {yellow}{System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}",
            $"{blue}|             /{reset}",
            $"{blue}└────────────'{reset}",
        $"{reset}" ];
            
            // Write splash screen to stderr when delivertostdout is enabled, stdout otherwise
            var splashOutput = deliverToStdout ? Console.Error : Console.Out;
            foreach (var line in envelope)
            {
                splashOutput.WriteLine(line);
            }


            _log.Information("Huherko FakeSMTP version {version}", version);
            _log.Information("https://github.com/traczpol-ai/Huherko-FakeSMTP");
            _log.Information(".NET Core runtime version: {netcoreruntime}", System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription);


            if (!Debugger.IsAttached && args.Contains("--service"))
            {
                if (!WindowsServiceHelpers.IsWindowsService())
                {
                    throw new CommandLineOptionsException(
                        "The --service flag is only valid when the application is running under the Windows Service Control Manager.\n" +
                        "To install Huherko FakeSMTP as a Windows service, run: Huherko.FakeSmtp --install-service\n" +
                        "Then start it with: sc.exe start HuherkoFakeSMTP");
                }
                IsService = true;
            }

            MapOptions<CommandLineOptions> commandLineOptions = CommandLineParser.TryParseCommandLine(args, isDesktopApp);

            CommandLineOptions cmdLineOptions = new CommandLineOptions();
            new ConfigurationBuilder().AddCommandLineOptions(commandLineOptions).Build().Bind(cmdLineOptions);
            fixedOptions?.Invoke(cmdLineOptions);

            if (!string.IsNullOrEmpty(cmdLineOptions.InstallPath))
            {
                Directory.SetCurrentDirectory(cmdLineOptions.InstallPath);
            }

            _log.Information("Install location: {installpath}", Directory.GetCurrentDirectory());

            var host = BuildWebHost(args.Where(arg => arg != "--service").ToArray(), cmdLineOptions, commandLineOptions, runServer: true);



            OpenDatabase(host);

            await host.StartAsync();


            var addressesFeature = host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
            var urls = addressesFeature.Addresses;

            foreach (var url in urls)
            {
                _log.Information("Now listening on: {url}", url);
            }

            return host;


        }


        /// <summary>
        /// Etap 3b: <c>--bootstrap-admin --admin-user &lt;login&gt;</c>. Buduje host (ta sama baza i katalog danych
        /// co usługa), ale go nie uruchamia. Hasło wyłącznie ze stdin; komunikaty na stderr, nie do logów.
        /// </summary>
        /// <remarks>O7 (ADR-039): z <paramref name="recovery"/> = <c>--reset-admin-password</c> (ten sam host i zasady stdin).</remarks>
        private static async Task<int> RunAdminCliAsync(string[] args, bool recovery)
        {
            SetupStaticLogger(args);
            _log = Log.ForContext<Program>();

            if (args.Any(a => a.StartsWith("--admin-pass", StringComparison.OrdinalIgnoreCase)
                              || a.StartsWith("--password", StringComparison.OrdinalIgnoreCase)))
            {
                Console.Error.WriteLine("The password cannot be passed as an argument (it would end up in the command history). Provide it on stdin.");
                return AdminBootstrapCli.ExitUsage;
            }

            try
            {
                MapOptions<CommandLineOptions> commandLineOptions = CommandLineParser.TryParseCommandLine(args, false);
                var cmdLineOptions = new CommandLineOptions();
                new ConfigurationBuilder().AddCommandLineOptions(commandLineOptions).Build().Bind(cmdLineOptions);

                if (!string.IsNullOrEmpty(cmdLineOptions.InstallPath))
                {
                    Directory.SetCurrentDirectory(cmdLineOptions.InstallPath);
                }

                using var host = BuildWebHost(Array.Empty<string>(), cmdLineOptions, commandLineOptions);

                var serverOptions = host.Services.GetRequiredService<IOptions<ServerOptions>>().Value;
                if (string.IsNullOrEmpty(serverOptions.Database))
                {
                    Console.Error.WriteLine("CLI bootstrap requires a persistent database (ServerOptions:Database); an in-memory database would vanish on exit.");
                    return AdminBootstrapCli.ExitUsage;
                }

                using var scope = host.Services.CreateScope();
                if (recovery)
                {
                    int recoveryExit = await AdminRecoveryCli.RunAsync(scope.ServiceProvider.GetRequiredService<IAdminRecoveryService>(),
                        cmdLineOptions.AdminUser, Console.In, Console.Error,
                        Console.IsInputRedirected ? null : AdminBootstrapCli.ReadHiddenLineFromConsole);
                    if (recoveryExit == AdminBootstrapCli.ExitOk)
                    {
                        await host.Services.GetRequiredService<IInitialAdminPasswordFile>()
                            .DeleteIfUsedAsync(scope.ServiceProvider.GetRequiredService<FakeSmtpDbContext>());
                        _log.Information("Administrator access recovered via CLI");
                    }

                    return recoveryExit;
                }

                var bootstrap = scope.ServiceProvider.GetRequiredService<IAdminBootstrapService>();
                int exitCode = await AdminBootstrapCli.RunAsync(bootstrap, cmdLineOptions.AdminUser, Console.In, Console.Error,
                    Console.IsInputRedirected ? null : AdminBootstrapCli.ReadHiddenLineFromConsole,
                    generateInto: cmdLineOptions.GeneratePassword ? host.Services.GetRequiredService<IInitialAdminPasswordFile>() : null);

                if (exitCode == AdminBootstrapCli.ExitOk)
                {
                    host.Services.GetRequiredService<IBootstrapTokenStore>().Invalidate();
                    _log.Information("First administrator created via CLI; bootstrap closed");
                }

                return exitCode;
            }
            catch (CommandLineOptionsException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return AdminBootstrapCli.ExitUsage;
            }
        }

        /// <summary>
        /// Etap 12 (ADR-032): <c>--deployment-info</c>. Buduje host jak <c>--bootstrap-admin</c> (ten sam katalog danych,
        /// baza i ustawienia), nie uruchamia serwerów i wypisuje na stdout JSON <see cref="Server.Deployment.DeploymentInfo"/>.
        /// Logi idą wtedy na stderr, żeby stdout był czystym JSON-em dla skryptów PowerShell.
        /// </summary>
        private static async Task<int> RunDeploymentInfoAsync(string[] args)
        {
            SetupStaticLogger(args);
            _log = Log.ForContext<Program>();

            try
            {
                MapOptions<CommandLineOptions> commandLineOptions = CommandLineParser.TryParseCommandLine(args, false);
                var cmdLineOptions = new CommandLineOptions();
                new ConfigurationBuilder().AddCommandLineOptions(commandLineOptions).Build().Bind(cmdLineOptions);

                if (!string.IsNullOrEmpty(cmdLineOptions.InstallPath))
                {
                    Directory.SetCurrentDirectory(cmdLineOptions.InstallPath);
                }

                using var host = BuildWebHost(Array.Empty<string>(), cmdLineOptions, commandLineOptions);
                string dataDir = Directory.GetCurrentDirectory();

                var serverOptions = host.Services.GetRequiredService<IOptions<ServerOptions>>().Value;
                var relayOptions = host.Services.GetRequiredService<IOptions<RelayOptions>>().Value;
                string urls = !string.IsNullOrEmpty(cmdLineOptions.Urls) ? cmdLineOptions.Urls : serverOptions.Urls;

                var listeners = await host.Services.GetRequiredService<Server.Listeners.IListenerStore>().ListAsync();
                bool bootstrapOpen;
                using (var scope = host.Services.CreateScope())
                {
                    bootstrapOpen = await scope.ServiceProvider.GetRequiredService<IAdminBootstrapService>().IsBootstrapOpenAsync();
                }

                var info = Server.Deployment.DeploymentInfoBuilder.Build(serverOptions, relayOptions, urls, listeners, bootstrapOpen,
                    dataDir,
                    cmdLineOptions.NoUserSettings ? null : Path.Join(dataDir, "appsettings.json"),
                    string.IsNullOrEmpty(serverOptions.Database) ? null : Path.GetFullPath(serverOptions.Database, dataDir),
                    host.Services.GetRequiredService<IBootstrapTokenStore>().FilePath);

                Console.Out.WriteLine(JsonSerializer.Serialize(info,
                    Server.Deployment.DeploymentInfoSerializationContext.Default.DeploymentInfo));
                return 0;
            }
            catch (CommandLineOptionsException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return Server.Deployment.DeploymentInfoCli.ExitUsage;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("deployment-info: " + ex.Message);
                return Server.Deployment.DeploymentInfoCli.ExitError;
            }
        }

        /// <summary>Opens and updates the database before the services start, so that a damaged file ends with an instruction instead of a stack trace.</summary>
        private static void OpenDatabase(IHost host)
        {
            try
            {
                using var scope = host.Services.CreateScope();
                scope.ServiceProvider.GetRequiredService<FakeSmtpDbContext>();
            }
            catch (SqliteException ex) when (DatabaseFileException.IsDamage(ex))
            {
                string database = host.Services.GetRequiredService<IOptions<ServerOptions>>().Value.Database;
                host.Dispose();
                throw new DatabaseFileException(Path.GetFullPath(database), ex);
            }
        }

        private static string GetContentRoot()
        {
            string installLocation = AppContext.BaseDirectory;

            if (Directory.Exists(Path.Join(installLocation, "wwwroot")))
            {
                return installLocation;
            }

            string cwd = Directory.GetCurrentDirectory();
            if (Directory.Exists(Path.Join(cwd, "wwwroot")))
            {
                return cwd;
            }

            throw new ApplicationException($"Unable to find wwwroot in either '{installLocation}' or the CWD '{cwd}'");
        }

        private static IHost BuildWebHost(string[] args, CommandLineOptions cmdLineOptions, MapOptions<CommandLineOptions> commandLineOptions,
            bool runServer = false)
        {
            var contentRoot = GetContentRoot();
            var dataDir = GetOrCreateDataDir(cmdLineOptions, contentRoot);
            _log.Information("DataDir: {dataDir}", dataDir);
            Directory.SetCurrentDirectory(dataDir);

            var cb = new ConfigurationBuilder()
                            .SetBasePath(contentRoot)
                            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true);

            _log.Information("Default settings file: {file}", Path.Join(contentRoot, "appsettings.json"));

            if (!cmdLineOptions.NoUserSettings)
            {
                cb = cb.AddJsonFile(Path.Join(dataDir, "appsettings.json"), optional: true, reloadOnChange: true);

                _log.Information("User settings file: {file}", Path.Join(dataDir, "appsettings.json"));
            }

            cb.AddEnvironmentVariables()
                .AddCommandLineOptions(commandLineOptions);
            var config = cb.Build();

            IHostBuilder builder = Host.CreateDefaultBuilder(args)
                .UseSerilog()
                .UseContentRoot(contentRoot)
                .ConfigureAppConfiguration(
                    (hostingContext, configBuilder) =>
                    {
                        var env = hostingContext.HostingEnvironment;

                        configBuilder.Sources.Clear();
                        foreach (var source in cb.Sources)
                        {
                            configBuilder.Sources.Add(source);
                        }
                        hostingContext.HostingEnvironment.EnvironmentName = config["Environment"];

                        if (cmdLineOptions.DebugSettings)
                        {
                            Console.Error.WriteLine(SettingsDebugRedactor.Serialize(new SettingsDebugInfo
                            {
                                CmdLineArgs = Environment.GetCommandLineArgs(),
                                CmdLineOptions = cmdLineOptions,
                                Sources = cb.Sources.Select(s =>
                                {
                                    var source = new ConfigurationBuilder().Add(s).Build();

                                    return new SettingsSourceDebugInfo
                                    {
                                        Description = s is JsonConfigurationSource js ? js.FileProvider.GetFileInfo(js.Path).PhysicalPath : s.ToString(),
                                        ServerOptions = source.GetSection("ServerOptions").Get<ServerOptionsSource>(),
                                        RelayOption = source.GetSection("RelayOptions").Get<RelayOptionsSource>(),
                                        DesktopOptions = source.GetSection("DesktopOptions").Get<DesktopOptionsSource>()
                                    };
                                }).ToArray(),
                                Result = new SettingsResultDebugInfo
                                {
                                    ServerOptions = config.GetSection("ServerOptions").Get<ServerOptions>(),
                                    RelayOption = config.GetSection("RelayOptions").Get<RelayOptions>(),
                                    DesktopOptions = config.GetSection("DesktopOptions").Get<DesktopOptions>()
                                }
                            }));
                        }


                    });


            builder.ConfigureWebHostDefaults((c) =>
            {
                c.UseStartup<Startup>();
                c.UseShutdownTimeout(TimeSpan.FromSeconds(10));


                ServerOptions serverOptions = config.GetSection("ServerOptions").Get<ServerOptions>();

                if (!string.IsNullOrEmpty(cmdLineOptions.Urls))
                {
                    c.UseUrls(cmdLineOptions.Urls.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(u => u.Trim()).ToArray());

                }
                else if (!string.IsNullOrEmpty(serverOptions.Urls))
                {
                    c.UseUrls(serverOptions.Urls.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(u => u.Trim()).ToArray());
                }

                // ADR-052: https:// z Urls używa certyfikatu TLS serwera, gdy ServerOptions:WebHttps = true.
                c.ConfigureKestrel(kestrel =>
                {
                    kestrel.AddServerHeader = false; // S8-004: no "Server: Kestrel" fingerprint
                    kestrel.ConfigureHttpsDefaults(https =>
                    {
                        https.ServerCertificateSelector = (_, _) =>
                            kestrel.ApplicationServices.GetRequiredService<Server.Tls.WebHttpsCertificateProvider>().GetCertificate();
                    });
                });

                c.ConfigureServices((webBuilderContext, services) =>
                {
                    services.AddSingleton(cmdLineOptions);
                    services.AddSingleton(commandLineOptions);
                    services.AddHostedService(sp => (FakeSmtpServer)sp.GetRequiredService<IFakeSmtpServer>());
                    services.AddHostedService(sp => sp.GetRequiredService<ImapServer>());
                    services.AddHostedService(sp => sp.GetRequiredService<Huherko.FakeSmtp.Server.Pop3.Pop3Server>());
                });
            });

            if (runServer)
            {
                builder.ConfigureServices(services => new SessionKeyProtection(config, dataDir, _log).AddTo(services)); // ADR-098
            }

            builder.UseWindowsService(s => s.ServiceName = "HuherkoFakeSMTP");




            return builder.Build();
        }

        private static string GetOrCreateDataDir(CommandLineOptions cmdLineOptions, string contentRoot)
        {
            string dataDir;

            if (Service.HostingEnvironmentHelper.IsRunningInProcessIIS())
            {
                // Under IIS in-process hosting, use a subdirectory of the content root so that
                // the user settings file is loaded from the same location it is saved to.
                // An explicit --baseappdatapath still takes precedence if specified.
                dataDir = !string.IsNullOrEmpty(cmdLineOptions.BaseAppDataPath)
                    ? cmdLineOptions.BaseAppDataPath
                    : Path.Join(contentRoot, "HuherkoFakeSMTP");
            }
            else
            {
                dataDir = DirectoryHelper.GetDataDir(cmdLineOptions);
            }

            if (!Directory.Exists(dataDir))
            {
                Directory.CreateDirectory(dataDir);
            }
            return dataDir;
        }

        public static void SetupStaticLogger(IEnumerable<string> args)
        {
            // Ensure UTF-8 console output for proper emoji/color support
            ConsoleHelper.EnsureUtf8Console();
            
            try
            {
                IConfigurationRoot configuration =
                   new ConfigurationBuilder()
                       .AddJsonFile("appsettings.json")
                       .Build();

                ServerLogService = new Service.ServerLogService();

                var logConfigBuilder = new LoggerConfiguration()
                    .WriteTo.Sink(ServerLogService);
                
                // Determine whether to use emojis based on terminal support
                bool useEmoji = ConsoleHelper.IsEmojiSupported;
                
                // Check if delivertostdout is enabled - if so, logs go to stderr to keep stdout clean for message content
                bool deliverToStdout = IsDeliverToStdoutEnabled(args);
                
                // Configure console logging with our custom formatter and sink
                // When delivertostdout is enabled, write to stderr; otherwise write to stdout
                logConfigBuilder.WriteTo.Sink(new Service.ConsoleStreamSink(
                    new ColoredConsoleFormatter(useEmoji),
                    useStdErr: deliverToStdout
                ));
                
                // Read other config from appsettings (log levels, enrichers, file sink, etc.)
                // but skip the console sink from config since we're setting it programmatically
                logConfigBuilder.ReadFrom.Configuration(configuration, new Serilog.Settings.Configuration.ConfigurationReaderOptions
                {
                    SectionName = "Serilog"
                });
                    
                if (args.Any(a => a.Equals("--service", StringComparison.OrdinalIgnoreCase)))
                {
#pragma warning disable CA1416 // Validate platform compatibility
                    logConfigBuilder.WriteTo.EventLog("HuherkoFakeSMTP");
#pragma warning restore CA1416 // Validate platform compatibility
                }
                Log.Logger = logConfigBuilder
                    .CreateLogger();
            }
            catch
            {
                //Ensure output goes somewhere if there's a config error.
                ServerLogService = new Service.ServerLogService();
                
                // Check if delivertostdout is enabled to route error logs to the correct stream
                bool deliverToStdout = IsDeliverToStdoutEnabled(args);
                
                var logConfigBuilder = new LoggerConfiguration().WriteTo.Sink(ServerLogService);
                if (args.Any(a => a.Equals("--service", StringComparison.OrdinalIgnoreCase)))
                {
#pragma warning disable CA1416 // Validate platform compatibility
                    logConfigBuilder.WriteTo.EventLog("HuherkoFakeSMTP");
#pragma warning restore CA1416 // Validate platform compatibility
                }
                else
                {
                    // Use the custom sink to ensure logs go to the correct stream even on error
                    logConfigBuilder.WriteTo.Sink(new Service.ConsoleStreamSink(
                        new ColoredConsoleFormatter(),
                        useStdErr: deliverToStdout
                    ));
                }
                Log.Logger = logConfigBuilder.CreateLogger();
                throw;
            }


        }
    }

    internal class SettingsDebugInfo
    {
        public string[] CmdLineArgs { get; set; }
        public CommandLineOptions CmdLineOptions { get; set; }

        public SettingsSourceDebugInfo[] Sources { get; set; }
        public SettingsResultDebugInfo Result { get; set; }
    }

    /// <summary>S11-032: the text of <c>--debugsettings</c> without passwords, because it ends up in service logs and support tickets.</summary>
    internal static class SettingsDebugRedactor
    {
        private const string Hidden = "***";

        public static string Serialize(SettingsDebugInfo info)
        {
            info.CmdLineArgs = info.CmdLineArgs?.Select(HideArgument).ToArray();
            JsonNode root = JsonSerializer.SerializeToNode(info, SettingsDebugInfoSerializationContext.Default.SettingsDebugInfo);
            HideValues(root);
            return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }

        // --relaypassword=x, --tlscertificatepassword:x, /user=name=password
        internal static string HideArgument(string argument) =>
            System.Text.RegularExpressions.Regex.Replace(argument ?? string.Empty, @"^(\W*[\w:]*(?:password|secret)[=:]|\W*user[=:][^=]*=).+$", "$1" + Hidden,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);

        private static void HideValues(JsonNode node)
        {
            if (node is JsonArray array)
            {
                foreach (JsonNode item in array) HideValues(item);
            }
            else if (node is JsonObject obj)
            {
                foreach (var (name, value) in obj.ToList())
                {
                    bool secret = name.EndsWith("password", StringComparison.OrdinalIgnoreCase) || name.EndsWith("secret", StringComparison.OrdinalIgnoreCase);
                    if (secret && value is JsonValue text && text.TryGetValue(out string clear) && !string.IsNullOrEmpty(clear))
                    {
                        obj[name] = Hidden;
                    }
                    else
                    {
                        HideValues(value);
                    }
                }
            }
        }
    }

    internal class SettingsSourceDebugInfo
    {
        public string Description { get; set; }
        public ServerOptionsSource ServerOptions { get; set; }
        public RelayOptionsSource RelayOption { get; set; }
        public DesktopOptionsSource DesktopOptions { get; set; }
    }

    internal class SettingsResultDebugInfo
    {
        public ServerOptions ServerOptions { get; set; }
        public RelayOptions RelayOption { get; set; }
        public DesktopOptions DesktopOptions { get; set; }
    }


    [JsonSourceGenerationOptions(WriteIndented = true)]
    [JsonSerializable(typeof(SettingsDebugInfo))]
    internal partial class SettingsDebugInfoSerializationContext : JsonSerializerContext
    {

    }

    /// <summary>
    /// Re-enables UTF-7 encoding for legacy email parsing on .NET 9+.
    ///
    /// Background: .NET 9+ blocks <c>Encoding.GetEncoding("utf-7")</c> and
    /// <c>Encoding.GetEncoding(65000)</c> with a <see cref="NotSupportedException"/>
    /// before registered providers are consulted for the codepage path.
    /// However, the NAME-based path (<c>Encoding.GetEncoding(string)</c>) DOES
    /// consult providers first.
    ///
    /// MimeKit resolves charset names by converting "utf-7" → codepage 65000 and
    /// calling <c>Encoding.GetEncoding(65000)</c> — which throws. To work around this
    /// we return a <see cref="Utf7WrapperEncoding"/> whose <c>CodePage</c> is set to
    /// a private-use value (65002) that is NOT blocked by .NET. MimeKit then caches
    /// "utf-7" → 65002 and calls <c>Encoding.GetEncoding(65002)</c>, which our
    /// provider intercepts and returns the working wrapper.
    /// </summary>
    internal sealed class Utf7EncodingProvider : System.Text.EncodingProvider
    {
        private static readonly Utf7WrapperEncoding _instance = new();

        public override System.Text.Encoding GetEncoding(string name)
        {
            if (name is null) return null;
            return name.Equals("utf-7", StringComparison.OrdinalIgnoreCase)
                || name.Equals("utf7", StringComparison.OrdinalIgnoreCase)
                || name.Equals("unicode-1-1-utf-7", StringComparison.OrdinalIgnoreCase)
                || name.Equals("csunicode11utf7", StringComparison.OrdinalIgnoreCase)
                ? _instance : null;
        }

        // 65002 is our private-use stand-in for UTF-7; it is not in .NET's internal
        // encoding table so providers ARE consulted for it.
        public override System.Text.Encoding GetEncoding(int codepage)
            => codepage == 65002 ? _instance : null;
    }

    /// <summary>
    /// A thin wrapper around <see cref="System.Text.Encoding.UTF7"/> that reports
    /// codepage 65002 instead of 65000, allowing it to be retrieved via
    /// <c>Encoding.GetEncoding(65002)</c> without hitting .NET 9+'s UTF-7 block.
    /// All actual encoding/decoding is delegated to the real UTF-7 encoding.
    /// </summary>
    internal sealed class Utf7WrapperEncoding : System.Text.Encoding
    {
#pragma warning disable SYSLIB0001
        private static readonly System.Text.Encoding Inner = System.Text.Encoding.UTF7;
#pragma warning restore SYSLIB0001

        // Report 65002 so MimeKit caches this codepage instead of the blocked 65000.
        public override int CodePage => 65002;
        public override string WebName => "utf-7";
        public override string EncodingName => "Unicode (UTF-7)";
        public override string HeaderName => "utf-7";
        public override string BodyName => "utf-7";
        public override bool IsMailNewsDisplay => true;
        public override bool IsMailNewsSave => true;

        public override int GetByteCount(char[] chars, int index, int count)
            => Inner.GetByteCount(chars, index, count);
        public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex)
            => Inner.GetBytes(chars, charIndex, charCount, bytes, byteIndex);
        public override int GetCharCount(byte[] bytes, int index, int count)
            => Inner.GetCharCount(bytes, index, count);
        public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex)
            => Inner.GetChars(bytes, byteIndex, byteCount, chars, charIndex);
        public override int GetMaxByteCount(int charCount) => Inner.GetMaxByteCount(charCount);
        public override int GetMaxCharCount(int byteCount) => Inner.GetMaxCharCount(byteCount);
        public override System.Text.Decoder GetDecoder() => Inner.GetDecoder();
        public override System.Text.Encoder GetEncoder() => Inner.GetEncoder();
    }
}
