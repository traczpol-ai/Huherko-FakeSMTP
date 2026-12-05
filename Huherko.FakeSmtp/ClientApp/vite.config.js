import { defineConfig } from 'vite';
import vue from '@vitejs/plugin-vue';
import { fileURLToPath } from 'url';
import path from 'path';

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
        outDir: "../wwwroot",
        emptyOutDir: true,
        sourcemap: true, // Enable source maps for production debugging
        rollupOptions: {
            output: {
                sourcemapExcludeSources: false
            }
        }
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