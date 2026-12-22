using System;
using System.Linq;

namespace Huherko.FakeSmtp.Server.Export
{
    /// <summary>
    /// S11-004: directory names inside an exported ZIP. The folder names come from the user whose messages are exported, and the archive
    /// may be opened by another person (EXPORT_OTHER_USERS), so a name such as <c>..</c> or <c>C:</c> must not leave the directory into
    /// which the archive is unpacked ("Zip Slip").
    /// </summary>
    public static class ArchivePath
    {
        /// <summary>The path of a folder (<c>A/B</c>) as an archive directory with a trailing slash; empty when there is no folder.</summary>
        public static string Directory(string folderPath)
        {
            if (string.IsNullOrEmpty(folderPath))
            {
                return string.Empty;
            }

            return string.Concat(folderPath.Split('/', '\\')
                .Where(segment => !string.IsNullOrWhiteSpace(segment))
                .Select(segment => Segment(segment) + "/"));
        }

        private static readonly string[] WindowsDeviceNames =
            new[] { "CON", "PRN", "AUX", "NUL" }.Concat(Enumerable.Range(1, 9).SelectMany(i => new[] { "COM" + i, "LPT" + i })).ToArray();

        private static string Segment(string name)
        {
            var safe = new string(name.Select(c => char.IsControl(c) || ":*?<>|\";".Contains(c) ? '_' : c).ToArray()).Trim();

            // Windows drops trailing dots and spaces, so ".. " or "..." could become ".." as well.
            string withoutDots = safe.TrimEnd('.', ' ');
            if (withoutDots.Length == 0)
            {
                return "_";
            }

            return WindowsDeviceNames.Contains(withoutDots.Split('.')[0].TrimEnd(), StringComparer.OrdinalIgnoreCase) ? "_" + withoutDots : withoutDots;
        }
    }
}
