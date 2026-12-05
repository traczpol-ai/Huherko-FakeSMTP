// Konfiguracja ESLint (format flat, ESLint 10). Odpowiada dawnej sekcji
// "eslintConfig" z package.json: eslint:recommended, vue3-essential
// i parser TypeScript dla plików .vue/.ts (bez pełnego zestawu reguł TS).
import js from "@eslint/js";
import pluginVue from "eslint-plugin-vue";
import globals from "globals";
import { defineConfigWithVueTs, vueTsConfigs } from "@vue/eslint-config-typescript";

export default defineConfigWithVueTs(
    // Jak dotąd lint obejmuje pliki .js i .vue; .ts (m.in. generowany ApiClient) nie.
    { ignores: ["node_modules/**", "dist/**", "../wwwroot/**", "coverage/**", "**/*.ts"] },
    js.configs.recommended,
    pluginVue.configs["flat/essential"],
    vueTsConfigs.base,
    {
        languageOptions: {
            ecmaVersion: 2021,
            globals: { ...globals.browser, ...globals.es2021 },
        },
    },
    {
        // Jak w @vue/eslint-config-typescript 13: nieużyte zmienne jako ostrzeżenia reguły TS.
        rules: {
            "no-unused-vars": "off",
            "@typescript-eslint/no-unused-vars": "warn",
        },
    },
    {
        // Typy TS w <script lang="ts"> sprawdza kompilator; no-undef daje tu fałszywe błędy
        // (zalecenie typescript-eslint).
        files: ["**/*.vue"],
        rules: { "no-undef": "off" },
    },
    {
        files: ["**/*.config.js", "**/*.config.cjs"],
        languageOptions: { globals: { ...globals.node } },
    },
);
