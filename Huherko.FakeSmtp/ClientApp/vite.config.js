import { defineConfig } from 'vite';
import vue from '@vitejs/plugin-vue';
import { fileURLToPath } from 'url';
import path from 'path';

// Podział bibliotek z node_modules na kilka stałych grup (zamiast jednego pliku index.js ~4 MB).
// Grupy są duże i stabilne, żeby uniknąć cyklicznych zależności między kawałkami.
const vendorGroups = [
    ['vendor-element-plus', /node_modules\/element-plus\//],
    ['vendor-element-plus-icons', /node_modules\/@element-plus\/icons-vue\//],
    ['vendor-ace', /node_modules\/(ace-builds|brace|vue3-ace-editor)\//],
    ['vendor-quill', /node_modules\/(quill|parchment|quill-delta|@vueup)\//],
    ['vendor-csstree', /node_modules\/(css-tree|mdn-data)\//],
];

function manualChunks(id) {
    if (!id.includes('node_modules')) {
        return undefined;
    }
    for (const [name, pattern] of vendorGroups) {
        if (pattern.test(id)) {
            return name;
        }
    }
    return 'vendor';
}

const filename = fileURLToPath(import.meta.url);
const pathSegments = path.dirname(filename);

export default defineConfig({
    plugins: [vue()],
    base: "./",
    resolve: {
        alias: {
            '@': path.resolve(pathSegments, './src'),
            // picomatch (przez micromatch z @jsx-email/doiuse-email) importuje node'owy "path";
            // w przeglądarce podstawiamy path-browserify zamiast pustego modułu "externalized".
            path: 'path-browserify',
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
        rollupOptions: {
            output: {
                sourcemapExcludeSources: false,
                manualChunks
            }
        },
        // Dwie największe niepodzielne biblioteki (element-plus importowany w całości: ~755 kB,
        // edytor ace: ~585 kB) przekraczają domyślne 500 kB; próg ustawiony tuż nad nimi,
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
    css: {
        preprocessorOptions: {
            // Vite 5.2 używa jeszcze starego JS API Sass; ostrzeżenie zniknie po aktualizacji Vite (>= 5.4 z api: 'modern').
            sass: {
                api: 'modern',
                silenceDeprecations: ['legacy-js-api']
            },
            scss: {
                api: 'modern',
                silenceDeprecations: ['legacy-js-api']
            }
        },
        devSourcemap: true // Enable CSS source maps in development
    }
})