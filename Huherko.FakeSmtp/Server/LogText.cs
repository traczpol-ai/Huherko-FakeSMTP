namespace Huherko.FakeSmtp.Server
{
    /// <summary>Text chosen by a client, prepared for the text log: a line break in it must not look like a new log entry.</summary>
    public static class LogText
    {
        public static string SingleLine(string value) => value?.Replace("\r", " ").Replace("\n", " ");
    }
}
