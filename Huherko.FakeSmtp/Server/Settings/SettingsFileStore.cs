using System;
using System.IO;

namespace Huherko.FakeSmtp.Server.Settings
{
    /// <summary>
    /// S11-025: the one way to write the editable settings file. The settings screen, the certificate service and the terminal
    /// interface each read the file, change a part of it and write it back, so they share <see cref="SyncRoot"/>; without it one
    /// of two simultaneous changes was lost. The file is replaced in one step, so an interrupted write leaves the old settings.
    /// </summary>
    internal static class SettingsFileStore
    {
        /// <summary>Hold it from reading the file to <see cref="Write"/>.</summary>
        public static readonly object SyncRoot = new();

        public static void Write(string path, string content)
        {
            // A link (for example a mounted configuration volume) stays a link: its target is replaced.
            string target = File.Exists(path) ? File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path : path;
            string temporary = target + ".tmp";
            try
            {
                File.WriteAllText(temporary, content);
                if (!OperatingSystem.IsWindows() && File.Exists(target))
                {
                    File.SetUnixFileMode(temporary, File.GetUnixFileMode(target));
                }

                File.Move(temporary, target, overwrite: true);
            }
            catch (Exception e) when (File.Exists(target) && e is IOException or UnauthorizedAccessException)
            {
                // The file can be writable where it cannot be replaced: a single file mounted into a container, or a read-only folder.
                TryDelete(temporary);
                File.WriteAllText(target, content);
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // nothing depends on the leftover
            }
        }
    }
}
