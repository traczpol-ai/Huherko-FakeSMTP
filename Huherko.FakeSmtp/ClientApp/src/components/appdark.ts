import { defineComponent, h, onBeforeUnmount, ref } from "vue";
import ClientSettingsManager from "@/ApiClient/ClientSettingsManager";

/**
 * Drop-in replacement for @vueuse/components UseDark. The vueuse version kept its own storage key
 * ("vueuse-color-scheme") and toggled the "dark" class on <html> itself, which fought with the
 * client settings (main.ts) and made the theme flip between page reloads.
 * Here the single source of truth is the client setting; isDark just mirrors the <html> class.
 */
export function nextDarkMode(isDark: boolean): "dark" | "light" {
    return isDark ? "light" : "dark";
}

export default defineComponent({
    name: "UseDark",
    setup(_props, { slots }) {
        const root = document.documentElement;
        const isDark = ref(root.classList.contains("dark"));
        const observer = new MutationObserver(() => { isDark.value = root.classList.contains("dark"); });
        observer.observe(root, { attributes: true, attributeFilter: ["class"] });
        onBeforeUnmount(() => observer.disconnect());

        const toggleDark = () => ClientSettingsManager.updateClientSettings({ darkMode: nextDarkMode(isDark.value) });

        return () => slots.default?.({ isDark: isDark.value, toggleDark });
    },
});
