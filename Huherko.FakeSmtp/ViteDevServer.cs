#if DEBUG
using System;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace Huherko.FakeSmtp
{
    /// <summary>
    /// Uruchamia serwer deweloperski Vite (<c>npm run dev</c>) dla trybu Development, jeśli jeszcze nie działa.
    /// Zastępuje pakiet VueCliMiddleware (porzucony od 2021 r., wciągał SpaServices.Extensions 6.0).
    /// </summary>
    internal static class ViteDevServer
    {
        public const int Port = 5173;
        private static readonly Regex ReadyPattern = new("VITE.*ready in", RegexOptions.Compiled);
        private static readonly SemaphoreSlim Lock = new(1, 1);
        private static Process process;

        public static async Task<Uri> EnsureStartedAsync(string clientAppPath)
        {
            var uri = new Uri($"http://127.0.0.1:{Port}");
            if (IsListening())
            {
                return uri;
            }

            await Lock.WaitAsync();
            try
            {
                if (IsListening())
                {
                    return uri;
                }

                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                bool windows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
                var psi = new ProcessStartInfo(windows ? "cmd" : "npm", windows ? "/c npm run dev" : "run dev")
                {
                    WorkingDirectory = clientAppPath,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };
                psi.Environment["NO_COLOR"] = "1";

                process = Process.Start(psi) ?? throw new InvalidOperationException("Nie udało się uruchomić npm run dev");
                process.OutputDataReceived += (_, e) =>
                {
                    if (e.Data == null) return;
                    Log.Logger.Information("[vite] {line}", e.Data);
                    if (ReadyPattern.IsMatch(e.Data)) ready.TrySetResult();
                };
                process.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data != null) Log.Logger.Warning("[vite] {line}", e.Data);
                };
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();

                var finished = await Task.WhenAny(ready.Task, process.WaitForExitAsync(), Task.Delay(TimeSpan.FromSeconds(120)));
                if (finished != ready.Task)
                {
                    throw new TimeoutException("Serwer Vite nie wystartował (npm run dev). Sprawdź log [vite].");
                }

                return uri;
            }
            finally
            {
                Lock.Release();
            }
        }

        private static bool IsListening()
        {
            try
            {
                using var client = new TcpClient();
                return client.ConnectAsync("127.0.0.1", Port).Wait(TimeSpan.FromMilliseconds(300)) && client.Connected;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void Stop()
        {
            try
            {
                if (process is { HasExited: false })
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception)
            {
                // proces mógł się już zakończyć
            }
        }
    }
}
#endif
