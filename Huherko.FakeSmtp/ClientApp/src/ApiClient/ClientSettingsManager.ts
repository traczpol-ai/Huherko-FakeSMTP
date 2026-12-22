import ClientSettings from "./ClientSettings";
import ClientSettingsController from "./ClientSettingsController";

export interface ClientSettingsData {
    pageSize: number;
    autoViewNewMessages: boolean;
    darkMode: string;
    /** ADR-049: brak w starszych zapisach = wartość domyślna serwera. */
    invertPreviewInDarkMode?: boolean;
    /** "cream" (domyślnie) lub "white"; brak w starszych zapisach = cream. */
    lightTheme?: string;
    /** ADR-085 (changed): colour scheme of the HTML preview, kept between messages and sessions. */
    previewColorScheme?: string;
    /** Device (screen format) of the HTML preview, restored after a page refresh; reset to Normal when another message is opened. */
    previewDevice?: string;
}

type SettingsChangeCallback = (oldSettings: ClientSettingsData | null, newSettings: ClientSettingsData) => void;

/** The server refuses more messages in one page (MessagesController.MaxPageSize). */
export const MAX_PAGE_SIZE = 1000;

/** S11-019: a size outside the range was stored and from then on the message list only showed an error. */
export function clampPageSize(value: unknown): number {
    const size = Math.trunc(Number(value));
    return Number.isFinite(size) ? Math.min(Math.max(size, 1), MAX_PAGE_SIZE) : 1;
}

export default class ClientSettingsManager {
    private static readonly STORAGE_KEY = "fakesmtp-client-settings";
    private static settingsChangeListeners: Set<SettingsChangeCallback> = new Set();

    /**
     * Emit settings change event to all registered listeners
     */
    private static emitSettingsChange(oldSettings: ClientSettingsData | null, newSettings: ClientSettingsData): void {
        this.settingsChangeListeners.forEach(callback => {
            try {
                callback(oldSettings, newSettings);
            } catch (error) {
                console.error('Error in settings change listener:', error);
            }
        });
    }

    /**
     * Get client settings, merging server defaults with locally stored user preferences
     */
    public static async getClientSettings(): Promise<ClientSettings> {
        // Get server defaults
        const serverSettings = await new ClientSettingsController().getClientSettings();

        // Get locally stored preferences
        const storedSettings = this.getStoredSettings();

        // Merge: local preferences override server defaults
        return new ClientSettings(
            clampPageSize(storedSettings?.pageSize ?? serverSettings.pageSize),
            storedSettings?.autoViewNewMessages ?? serverSettings.autoViewNewMessages,
            storedSettings?.darkMode ?? serverSettings.darkMode,
            storedSettings?.invertPreviewInDarkMode ?? serverSettings.invertPreviewInDarkMode ?? true,
            storedSettings?.lightTheme === "white" ? "white" : "cream"
        );
    }

    /**
     * Save client settings to local storage
     */
    public static saveClientSettings(settings: ClientSettings): void {
        const oldSettings = this.getStoredSettings();
        const settingsToStore: ClientSettingsData = {
            pageSize: settings.pageSize,
            autoViewNewMessages: settings.autoViewNewMessages,
            darkMode: settings.darkMode,
            invertPreviewInDarkMode: settings.invertPreviewInDarkMode,
            lightTheme: settings.lightTheme,
            previewColorScheme: oldSettings?.previewColorScheme,
            previewDevice: oldSettings?.previewDevice
        };
        localStorage.setItem(this.STORAGE_KEY, JSON.stringify(settingsToStore));
        this.emitSettingsChange(oldSettings, settingsToStore);
    }

    /**
     * Update specific client settings and save to local storage
     */
    public static updateClientSettings(updates: Partial<ClientSettingsData>): void {
        const oldSettings = this.getStoredSettings();
        const currentSettings = oldSettings || { pageSize: 30, autoViewNewMessages: false, darkMode: "follow" };
        const updatedSettings: ClientSettingsData = { ...currentSettings, ...updates };
        localStorage.setItem(this.STORAGE_KEY, JSON.stringify(updatedSettings));
        this.emitSettingsChange(oldSettings, updatedSettings);
    }

    /**
     * Get locally stored settings (public accessor)
     */
    public static getStoredSettings(): ClientSettingsData | null {
        try {
            const stored = localStorage.getItem(this.STORAGE_KEY);
            return stored ? JSON.parse(stored) : null;
        } catch (e) {
            console.warn("Failed to parse stored client settings:", e);
            return null;
        }
    }

    /**
     * Clear locally stored settings (reset to server defaults)
     */
    public static clearStoredSettings(): void {
        localStorage.removeItem(this.STORAGE_KEY);
    }

    /**
     * Listen for settings changes
     */
    public static onSettingsChanged(callback: SettingsChangeCallback): () => void {
        this.settingsChangeListeners.add(callback);

        // Return unsubscribe function
        return () => {
            this.settingsChangeListeners.delete(callback);
        };
    }
}