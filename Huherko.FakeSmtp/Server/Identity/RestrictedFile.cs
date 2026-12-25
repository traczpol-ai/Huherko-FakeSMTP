using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Huherko.FakeSmtp.Server.Identity
{
    /// <summary>
    /// Creates a file with a secret that only the account of the process may read
    /// (Unix: 0600; Windows: ACL without inheritance for the current account, SYSTEM and Administrators).
    /// </summary>
    internal static class RestrictedFile
    {
        public static void WriteNew(string path, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            byte[] data = Encoding.UTF8.GetBytes(content);

            if (OperatingSystem.IsWindows())
            {
                var security = new FileSecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                foreach (var sid in new[]
                         {
                             WindowsIdentity.GetCurrent().User,
                             new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                             new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                         })
                {
                    security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
                }

                using FileStream fs = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl,
                    FileShare.None, 4096, FileOptions.None, security);
                fs.Write(data);
            }
            else
            {
                using var fs = new FileStream(path, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                });
                fs.Write(data);
            }
        }
    }
}
