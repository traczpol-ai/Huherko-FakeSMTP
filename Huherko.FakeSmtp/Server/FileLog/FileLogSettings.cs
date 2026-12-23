using System;
using System.IO;
using Huherko.FakeSmtp.Server.Settings;

namespace Huherko.FakeSmtp.Server.FileLog
{
    /// <summary>ADR-093: limits of the settings, for the panel (<see cref="Validate"/>) and for values from a file or the command line (clamped).</summary>
    public static class FileLogSettings
    {
        public const int MaxDays = 3650;
        public const int MaxFileMb = 1024;
        public const int MaxTotalMb = 1_000_000;
        public const string DefaultDirectory = "logs";

        public static string Validate(ApiModel.Server server)
        {
            if (server.FileLogFormat != null && !Array.Exists(Enum.GetNames<FileLogFormat>(), n => n == server.FileLogFormat))
            {
                return $"Log file format must be one of: {string.Join(", ", Enum.GetNames<FileLogFormat>())}.";
            }

            if (server.FileLogRetentionDays is < 1 or > MaxDays)
            {
                return $"Log file retention must be between 1 and {MaxDays} days.";
            }

            if (server.FileLogMaxFileSizeMb is < 1 or > MaxFileMb)
            {
                return $"Maximum log file size must be between 1 and {MaxFileMb} MB.";
            }

            if (server.FileLogMaxTotalSizeMb is < 1 or > MaxTotalMb || server.FileLogMaxTotalSizeMb < server.FileLogMaxFileSizeMb)
            {
                return $"Disk space for log files must be at least the maximum file size and at most {MaxTotalMb} MB.";
            }

            return null;
        }

        public static int Days(ServerOptions o) => Math.Clamp(o.FileLogRetentionDays, 1, MaxDays);

        public static long FileBytes(ServerOptions o) => Math.Clamp(o.FileLogMaxFileSizeMb, 1, MaxFileMb) * 1024L * 1024L;

        public static long TotalBytes(ServerOptions o) => Math.Max(FileBytes(o), Math.Clamp(o.FileLogMaxTotalSizeMb, 1, MaxTotalMb) * 1024L * 1024L);

        /// <summary>Full path; a relative one is inside the data directory, which is the current directory of the process.</summary>
        public static string Directory(ServerOptions o) =>
            Path.GetFullPath(string.IsNullOrWhiteSpace(o.FileLogDirectory) ? DefaultDirectory : o.FileLogDirectory.Trim().Trim('"'));
    }
}
