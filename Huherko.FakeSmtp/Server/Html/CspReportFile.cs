using System;
using System.IO;
using System.Text;
using Huherko.FakeSmtp.Service;

namespace Huherko.FakeSmtp.Server.Html
{
    /// <summary>
    /// RA-009: file with the distinct CSP violations (one sanitized line each, as written by <see cref="CspViolationLog"/>), kept next to the
    /// editable settings file so an administrator can download it from the web UI (<c>GET api/admin/csp-reports</c>). Capped at 1 MB:
    /// when the file is full it moves to <c>csp-reports.log.1</c> (replacing the older one) and a new file starts.
    /// </summary>
    public sealed class CspReportFile
    {
        public const string FileName = "csp-reports.log";
        public const long MaxBytes = 1024 * 1024;

        private readonly IHostingEnvironmentHelper hosting;
        private readonly object gate = new();
        private readonly FileLog.IFileLog fileLog;

        public CspReportFile(IHostingEnvironmentHelper hosting, FileLog.IFileLog fileLog = null)
        {
            this.hosting = hosting;
            this.fileLog = fileLog;
        }

        private string Directory
        {
            get
            {
                if (hosting != null && hosting.SettingsAreEditable)
                {
                    string settingsFile = hosting.GetEditableSettingsFilePath();
                    if (!string.IsNullOrEmpty(settingsFile))
                    {
                        return Path.GetDirectoryName(Path.GetFullPath(settingsFile));
                    }
                }

                return Path.Combine(Path.GetTempPath(), "fakesmtp");
            }
        }

        public string FilePath => Path.Combine(Directory, FileName);

        public void Append(string line)
        {
            if (string.IsNullOrEmpty(line))
            {
                return;
            }

            fileLog?.Write(FileLog.FileLogRecord.FromCsp(line, DateTime.UtcNow));
            try
            {
                lock (gate)
                {
                    string path = FilePath;
                    System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path));
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length > MaxBytes)
                    {
                        File.Move(path, path + ".1", true);
                    }

                    File.AppendAllText(path, $"{DateTime.UtcNow:O} {line}{Environment.NewLine}", new UTF8Encoding(false));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Serilog.Log.ForContext<CspReportFile>().Warning(ex, "Could not write the CSP report file");
            }
        }

        /// <summary>Whole current file (the older rotated file first), or an empty string when nothing was reported.</summary>
        public string ReadAll()
        {
            try
            {
                lock (gate)
                {
                    string path = FilePath;
                    var sb = new StringBuilder();
                    if (File.Exists(path + ".1"))
                    {
                        sb.Append(File.ReadAllText(path + ".1", Encoding.UTF8));
                    }

                    if (File.Exists(path))
                    {
                        sb.Append(File.ReadAllText(path, Encoding.UTF8));
                    }

                    return sb.ToString();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return string.Empty;
            }
        }

        public void Clear()
        {
            try
            {
                lock (gate)
                {
                    File.Delete(FilePath);
                    File.Delete(FilePath + ".1");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Serilog.Log.ForContext<CspReportFile>().Warning(ex, "Could not delete the CSP report file");
            }
        }
    }
}
