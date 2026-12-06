export default class ClientSettings {
    constructor(pageSize: number, autoViewNewMessages: boolean = false, darkMode: string = "follow", invertPreviewInDarkMode: boolean = true) {
        this.pageSize = pageSize;
        this.autoViewNewMessages = autoViewNewMessages;
        this.darkMode = darkMode;
        this.invertPreviewInDarkMode = invertPreviewInDarkMode;
    }

    pageSize: number;
    autoViewNewMessages: boolean;
    darkMode: string;
    /** ADR-049: false = podgląd wiadomości w trybie ciemnym bez odwracania kolorów. */
    invertPreviewInDarkMode: boolean;
}
