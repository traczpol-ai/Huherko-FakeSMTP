using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.Service
{
    public interface IHostingEnvironmentHelper
    {
        string GetEditableSettingsFilePath();

        string GetDefaultSettingsFilePath();

        bool IsRunningInContainer();

        bool SettingsAreEditable { get; }
    }

    public class HostingEnvironmentHelper : IHostingEnvironmentHelper
    {
        private readonly IHostEnvironment hostEnvironment;
        private readonly CommandLineOptions commandLineOptions;
        private readonly IOptionsMonitor<ServerOptions> serverOptions;

        // Etap 10b (ADR-028): upstream wstrzykiwał IOptionsMonitor<CommandLineOptions>, którego nic nie konfiguruje,
        // więc --baseappdatapath i --nousersettings były tu ignorowane: POST /api/server zapisywał ustawienia do
        // %APPDATA%/HuherkoFakeSMTP (pliku, którego proces nie czytał). Teraz to ta sama instancja, którą widzi Program.
        public HostingEnvironmentHelper(IHostEnvironment hostEnvironment, IOptionsMonitor<ServerOptions> serverOptions, CommandLineOptions commandLineOptions)
        {
            this.hostEnvironment = hostEnvironment;
            this.commandLineOptions = commandLineOptions ?? new CommandLineOptions();
            this.serverOptions = serverOptions;
        }

        /// <summary>
        /// Check if this process is running on Windows in an in process instance in IIS
        /// </summary>
        /// <returns>True if Windows and in an in process instance on IIS, false otherwise</returns>
        internal static bool IsRunningInProcessIIS()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return false;
            }

            var processName = Path.GetFileNameWithoutExtension(Process.GetCurrentProcess().ProcessName);
            return (processName.Contains("w3wp", StringComparison.OrdinalIgnoreCase) ||
                    processName.Contains("iisexpress", StringComparison.OrdinalIgnoreCase));
        }

        public bool IsRunningInContainer()
        {
            return Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";
        }

        public bool SettingsAreEditable
        {
            get
            {
                if (serverOptions.CurrentValue.LockSettings)
                {
                    return false;
                }

                string editableSettingsFile = GetEditableSettingsFilePath();
                if (string.IsNullOrEmpty(editableSettingsFile))
                {
                    return false;
                }

                if (File.Exists(editableSettingsFile))
                {
                    //Test file can be opened in write mode
                    return CanOpenForWrite(editableSettingsFile);
                }

                //Settings file does not exist yet. Test access to write a file to the parent dir
                string settingsFolder = Path.GetDirectoryName(editableSettingsFile);
                if (!Directory.Exists(settingsFolder))
                {
                    try
                    {
                        Directory.CreateDirectory(settingsFolder);
                    }
                    catch (Exception)
                    {
                        return false;
                    }
                }

                string testFileName;
                do
                {
                    testFileName = Path.Combine(settingsFolder, Guid.NewGuid().ToString());
                } while (File.Exists(testFileName));

                try
                {
                    File.OpenWrite(testFileName).Close();
                    File.Delete(testFileName);
                    return true;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// Checks that a file can be opened for writing. The file is opened with sharing allowed and a short retry on sharing
        /// violations: right after a restart or a settings write the file is briefly held by the configuration reload or by
        /// a scanner, and a plain exclusive open made the panel wrongly report "settings are locked" (HTTP 409).
        /// </summary>
        private static bool CanOpenForWrite(string path)
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    return true;
                }
                catch (UnauthorizedAccessException)
                {
                    return false;
                }
                catch (IOException) when (attempt < 5)
                {
                    System.Threading.Thread.Sleep(100 * (attempt + 1));
                }
                catch (IOException)
                {
                    return false;
                }
            }

            return false;
        }


        public string GetDefaultSettingsFilePath()
        {
            return Path.Join(hostEnvironment.ContentRootPath, "appsettings.json");
        }

        /// <summary>
        /// Get path to appsettings.json to which settings changed at runtime should be saved.
        /// For IIS this is inside the runtime directory.
        /// </summary>
        /// <returns>appsettings.json filePath</returns>
        public string GetEditableSettingsFilePath()
        {
            string dataDir;

            if (!string.IsNullOrEmpty(commandLineOptions.BaseAppDataPath))
            {
                // Explicit path always takes precedence
                dataDir = commandLineOptions.BaseAppDataPath;
            }
            else if (commandLineOptions.NoUserSettings)
            {
                return null;
            }
            else if (IsRunningInProcessIIS())
            {
                dataDir = Path.Join(hostEnvironment.ContentRootPath, "HuherkoFakeSMTP");
            }
            else
            {
                dataDir = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HuherkoFakeSMTP");
            }
            return Path.Join(dataDir, "appsettings.json");
        }
    }
}