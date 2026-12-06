namespace Huherko.FakeSmtp.Server.Settings
{
    public record ClientOptions
    {
        /// <summary>
        /// Page size for message pagination
        /// </summary>
        public int PageSize { get; set; } = 25;

        /// <summary>
        /// Whether to automatically view new messages as they arrive
        /// </summary>
        public bool AutoViewNewMessages { get; set; } = false;

        /// <summary>
        /// Dark mode setting: "follow" (default), "dark", or "light"
        /// </summary>
        public string DarkMode { get; set; } = "follow";

        /// <summary>
        /// ADR-049: czy w trybie ciemnym odwracać kolory podglądu wiadomości (HTML bez obsługi trybu ciemnego
        /// i tekst). <c>false</c> pokazuje wiadomość tak, jak wygląda u odbiorcy w trybie jasnym.
        /// </summary>
        public bool InvertPreviewInDarkMode { get; set; } = true;
    }
}