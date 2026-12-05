using System;
using System.IO;

namespace Huherko.FakeSmtp
{
    public static class DirectoryHelper
    {
        public static string GetDataDir(CommandLineOptions options)
        {
            return string.IsNullOrEmpty(options.BaseAppDataPath)
                ? Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HuherkoFakeSMTP")
                : options.BaseAppDataPath;
        }
    }
}