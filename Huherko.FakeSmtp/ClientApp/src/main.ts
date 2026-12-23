import './css/site.css';
import { createApp } from 'vue';
import Element from 'element-plus';
import axios from "axios";
import App from '@/components/app/app.vue';
import useIcons from './icons';
import HelpLink from '@/components/helplink.vue';
import ClientSettingsManager from "@/ApiClient/ClientSettingsManager";
import { router, setGlobalRouter } from './router';
import BrandingController from '@/ApiClient/BrandingController';
import { applyBranding } from '@/branding';
import { getCachedAccount, onSignedIn, setAccount } from './AccountState';

// Etap 3c: token antiforgery z cookie XSRF-TOKEN trafia do nagłówka X-XSRF-TOKEN (tylko to samo pochodzenie).
axios.defaults.xsrfCookieName = 'XSRF-TOKEN';
axios.defaults.xsrfHeaderName = 'X-XSRF-TOKEN';

// Manage initial theme based on client settings (stored value first for no-flash),
// then merge with server defaults when available. Also listen for changes to
// the client settings so the UI updates immediately when the user changes the preference.
// Keep track of current client dark mode mode ("dark" | "light" | "follow")
let currentClientDarkMode: string | null = null;

const prefersDarkMedia = window.matchMedia ? window.matchMedia('(prefers-color-scheme: dark)') : null;
// Listener to update the page when system preference changes while in "follow" mode
let systemPrefListener: ((e: MediaQueryListEvent) => void) | null = null;

function applyDarkMode(mode: string | null) {
    currentClientDarkMode = mode ?? 'follow';

    if (mode === 'dark') {
        document.documentElement.classList.add('dark');
        // stop listening to system changes
        if (prefersDarkMedia && systemPrefListener) prefersDarkMedia.removeEventListener('change', systemPrefListener);
    } else if (mode === 'light') {
        document.documentElement.classList.remove('dark');
        if (prefersDarkMedia && systemPrefListener) prefersDarkMedia.removeEventListener('change', systemPrefListener);
    } else {
        // follow system
        const systemDark = prefersDarkMedia ? prefersDarkMedia.matches : false;
        if (systemDark) document.documentElement.classList.add('dark');
        else document.documentElement.classList.remove('dark');

        // ensure we are listening for changes
        if (prefersDarkMedia) {
            // remove previous listener first
            if (systemPrefListener) prefersDarkMedia.removeEventListener('change', systemPrefListener);
            systemPrefListener = (e: MediaQueryListEvent) => {
                if (currentClientDarkMode === 'follow') {
                    if (e.matches) document.documentElement.classList.add('dark');
                    else document.documentElement.classList.remove('dark');
                }
            };
            prefersDarkMedia.addEventListener('change', systemPrefListener);
        }
    }
}

// ADR-049 (upstream issue #2156): bez odwracania kolorów podglądu wiadomości w trybie ciemnym.
// Klasa na <html>, reguły w css/site.css; filtr działa na elemencie iframe, więc sandbox i CSP podglądu bez zmian.
function applyPreviewInvert(invert: boolean | undefined | null) {
    document.documentElement.classList.toggle('no-preview-invert', invert === false);
}

function applyLightTheme(theme: string | undefined | null) {
    document.documentElement.classList.toggle('theme-white', theme === 'white');
}

// Apply any locally stored setting immediately to avoid flicker on load
try {
    const stored = ClientSettingsManager.getStoredSettings();
    if (stored && stored.darkMode) {
        applyDarkMode(stored.darkMode);
    }
    applyPreviewInvert(stored?.invertPreviewInDarkMode);
    applyLightTheme(stored?.lightTheme);
} catch (e) {
    console.warn('Failed to read stored client settings for dark mode:', e);
}

// The server defaults need a session, so they are read after the sign-in and then applied together with the stored values.
onSignedIn(() => {
    ClientSettingsManager.getClientSettings().then(s => {
        applyDarkMode(s.darkMode);
        applyPreviewInvert(s.invertPreviewInDarkMode);
        applyLightTheme(s.lightTheme);
    }).catch(e => console.warn('Failed to load client settings for dark mode:', e));
});

// Listen for live changes to client settings (e.g., via settings dialog save)
ClientSettingsManager.onSettingsChanged((oldSettings, newSettings) => {
    try {
        applyDarkMode(newSettings.darkMode);
        applyLightTheme(newSettings.lightTheme);
        // Brak wartości w lokalnym zapisie = domyślna serwera, którą stosuje getClientSettings().
        if (newSettings.invertPreviewInDarkMode !== undefined) applyPreviewInvert(newSettings.invertPreviewInDarkMode);
    } catch (e) {
        console.error('Error applying dark mode from client settings change:', e);
    }
});

const supportedBrowser = typeof (document.createElement("p").style.flex) != "undefined" && Object.prototype.hasOwnProperty.call(window, "Reflect") && Object.prototype.hasOwnProperty.call(window, "Promise");

if (!supportedBrowser) {

    (<HTMLElement>document.getElementById("loading")).style.display = "none";
    (<HTMLElement>document.getElementById("oldbrowser")).style.display = "block";

} else {

    // ADR-071: własna nazwa i logo instancji; domyślny branding zostaje, gdy odczyt się nie uda.
    new BrandingController().getPublic().then(applyBranding).catch(() => { /* domyślny branding */ });

    const app = createApp(App);
    app.use(Element);
    app.component('helplink', HelpLink);
    useIcons(app);
    app.use(router);
    
    // Store router globally for class components
    setGlobalRouter(router);
    
    app.mount('#app-root')

    axios.interceptors.response.use(response => {

        fixDates(response.data);
        return response;
    }, error => {
        // Sesja wygasła lub została unieważniona: wracamy do logowania z czystym stanem aplikacji.
        const url: string = error?.config?.url ?? '';
        // Tylko gdy byliśmy zalogowani: żądania wysłane przed zalogowaniem nie mogą wywołać pętli przeładowań.
        if (error?.response?.status === 401 && !url.startsWith('api/account/') && getCachedAccount()?.isAuthenticated) {
            setAccount(null);
            const current = router.currentRoute.value;
            if (current.path !== '/login') {
                window.location.hash = '#/login?redirect=' + encodeURIComponent(current.fullPath);
                window.location.reload();
            }
        }
        return Promise.reject(error);
    });
}

const dateRegex = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2}(?:\.\d*))(?:Z|(\+|-)([\d|:]*))?$/;

function fixDates(data: any) {

    if (data instanceof Array) {
        for (const item of data) {
            fixDates(item)
        }
    } else {
        for (const property in data) {
            const value = data[property];

            if (typeof value === "string") {
                if (dateRegex.test(value)) {
                    data[property] = new Date(value);
                }
            } else {
                fixDates(value);
            }
        }
    }
}




