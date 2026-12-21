import { defineConfig } from 'vite';
import vue from '@vitejs/plugin-vue';
import { fileURLToPath } from 'url';
import path from 'path';

// Podział bibliotek z node_modules na kilka stałych grup (zamiast jednego pliku index.js ~4 MB).
// Grupy są duże i stabilne, żeby uniknąć cyklicznych zależności między kawałkami.
// Kolejność = priorytet: Rolldown dołącza do grupy także zależności złapanych modułów,
// więc wspólne biblioteki (Vue, ikony) muszą mieć własne grupy przed element-plus.
const vendorGroups = [
    ['vendor-vue', /node_modules\/(vue|@vue)\//],
    ['vendor-element-plus-icons', /node_modules\/@element-plus\/icons-vue\//],
    // Zależności element-plus osobno, żeby jego kawałek zawierał tylko sam element-plus.
    ['vendor-element-plus-deps', /node_modules\/(lodash-es|lodash-unified|@floating-ui|@popperjs|dayjs|async-validator|@ctrl\/tinycolor|memoize-one|normalize-wheel-es|@sxzz|escape-html)\//],
    ['vendor-element-plus', /node_modules\/element-plus\//],
    ['vendor-ace', /node_modules\/(ace-builds|brace|vue3-ace-editor)\//],
    ['vendor-quill', /node_modules\/(quill|parchment|quill-delta|@vueup)\//],
    ['vendor-csstree', /node_modules\/(css-tree|mdn-data)\//],
];

// Vite 8 (Rolldown): grupy podziału kodu zamiast przestarzałego manualChunks.
// Reszta node_modules trafia do "vendor".
const codeSplittingGroups = [
    ...vendorGroups.map(([name, test], index) => ({ name, test, priority: 100 - index })),
    { name: 'vendor', test: /node_modules/, priority: 1 },
];

const filename = fileURLToPath(import.meta.url);
const pathSegments = path.dirname(filename);

export default defineConfig({
    plugins: [vue()],
    // Komponenty używają dekoratorów vue-facing-decorator w starej składni TypeScript (experimentalDecorators).
    // Vite 8 transpiluje przez Oxc, który bez tej opcji zostawia "@Component" w kodzie i przeglądarka
    // zgłasza błąd składni (pusta strona).
    oxc: {
        decorator: { legacy: true }
    },
    base: "./",
    resolve: {
        alias: {
            '@': path.resolve(pathSegments, './src'),
            // picomatch (przez micromatch z @jsx-email/doiuse-email) importuje node'owy "path";
            // w przeglądarce podstawiamy path-browserify zamiast pustego modułu "externalized".
            path: 'path-browserify',
            // html-validate compiles its JSON schemas with new Function() (Ajv); that needs 'unsafe-eval' in the
            // CSP. The shim accepts the (application-supplied) configuration without compiling anything.
            ajv: path.resolve(pathSegments, './src/workers/ajvNoEval.js'),
        },
        extensions: ['.mjs', '.js', '.ts', '.jsx', '.tsx', '.json'],
    },
    define: {
        'process.env': {},
        'process.platform': null,
        'process.version': null
    },
    build: {
        outDir: process.env.VITE_OUTDIR || "../wwwroot",
        emptyOutDir: true,
        sourcemap: true, // Enable source maps for production debugging
        rolldownOptions: {
            output: {
                sourcemapExcludeSources: false,
                codeSplitting: {
                    groups: codeSplittingGroups
                }
            }
        },
        // Dwie największe niepodzielne biblioteki (element-plus importowany w całości: ~770 kB,
        // edytor ace: ~635 kB) przekraczają domyślne 500 kB; próg ustawiony tuż nad nimi,
        // żeby ostrzeżenie nadal łapało każdy nowy, nadmiernie urośnięty kawałek.
        chunkSizeWarningLimit: 800
    },
    server: {
        host: '127.0.0.1',
        port: 5173,
        strictPort: true,
        cors: true
    },
    worker: {
        format: 'es'
    },
    dev: {
        // Mapy źródeł JS i CSS w trybie deweloperskim (dawne css.devSourcemap).
        sourcemap: { js: true, css: true }
    }
})