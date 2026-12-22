using System;
using System.Diagnostics;
using System.Text;
using System.Threading;

namespace Huherko.FakeSmtp.MsiActions
{
    /// <summary>
    /// Uruchamia pwsh.exe z poleceniem (-EncodedCommand), opcjonalnie podaje jedną linię na stdin (hasło administratora),
    /// przekazuje każdą linię wyjścia do logu MSI i zwraca kod wyjścia oraz ostatnie linie błędu.
    /// </summary>
    public static class ScriptRunner
    {
        public sealed class Result
        {
            public int ExitCode { get; set; }

            public bool TimedOut { get; set; }

            public string LastError { get; set; }
        }

        public static Result Run(string pwshPath, string command, string stdinLine, TimeSpan timeout, Action<string> onOutput, Action<string> onProgress)
        {
            var psi = new ProcessStartInfo
            {
                FileName = pwshPath,
                Arguments = InstallerConfig.BuildPwshArguments(command),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System),
            };

            var lastError = new StringBuilder();
            var sync = new object();
            using (var process = new Process { StartInfo = psi })
            using (var outDone = new ManualResetEvent(false))
            using (var errDone = new ManualResetEvent(false))
            {
                process.OutputDataReceived += (s, e) =>
                {
                    if (e.Data == null) { outDone.Set(); return; }
                    lock (sync)
                    {
                        onOutput(e.Data);
                        if (e.Data.StartsWith("==> ", StringComparison.Ordinal)) onProgress?.Invoke(e.Data.Substring(4));
                    }
                };
                process.ErrorDataReceived += (s, e) =>
                {
                    if (e.Data == null) { errDone.Set(); return; }
                    lock (sync)
                    {
                        onOutput("[stderr] " + e.Data);
                        if (e.Data.Trim().Length > 0)
                        {
                            lastError.AppendLine(e.Data.Trim());
                            if (lastError.Length > 4000) lastError.Remove(0, lastError.Length - 4000);
                        }
                    }
                };

                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                // UTF-8 bez BOM: pwsh czyta stdin jako UTF-8, a hasło może mieć polskie znaki.
                using (var stdin = new System.IO.StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)))
                {
                    if (stdinLine != null)
                    {
                        stdin.Write(stdinLine);
                        stdin.Write('\n');
                    }
                }

                if (!process.WaitForExit((int)timeout.TotalMilliseconds))
                {
                    try { process.Kill(); } catch (InvalidOperationException) { }
                    return new Result { ExitCode = -1, TimedOut = true, LastError = lastError.ToString() };
                }

                process.WaitForExit();
                outDone.WaitOne(5000);
                errDone.WaitOne(5000);
                return new Result { ExitCode = process.ExitCode, LastError = ExtractMessage(lastError.ToString()) };
            }
        }

        /// <summary>Komunikat "ERROR (kod): ..." z install-service.ps1, a gdy go nie ma, ostatnie linie stderr.</summary>
        public static string ExtractMessage(string stderr)
        {
            if (string.IsNullOrWhiteSpace(stderr)) return string.Empty;
            string[] lines = stderr.Replace("\r", string.Empty).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                if (lines[i].StartsWith("ERROR (", StringComparison.Ordinal)) return lines[i];
            }

            int take = Math.Min(3, lines.Length);
            return string.Join(" ", lines, lines.Length - take, take);
        }
    }
}
