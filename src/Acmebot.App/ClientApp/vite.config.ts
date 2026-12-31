import { fileURLToPath, URL } from 'node:url';

import vue from '@vitejs/plugin-vue';
import { defineConfig } from 'vite';

const apiOrigin = process.env.ACMEBOT_API_ORIGIN;
const buildSourceMap = process.env.ACMEBOT_BUILD_SOURCEMAP === 'true';
const acmebotVersion = normalizeVersion(process.env.ACMEBOT_VERSION);
const acmebotCommitHash = normalizeCommitHash(process.env.ACMEBOT_COMMIT_HASH ?? process.env.GITHUB_SHA);

function normalizeVersion(value: string | undefined): string {
  const version = value?.trim();

  if (!version) {
    return 'v1.0.0';
  }

  if (/^v?\d/i.test(version)) {
    return version.startsWith('v') || version.startsWith('V') ? `v${version.slice(1)}` : `v${version}`;
  }

  return version;
}

function normalizeCommitHash(value: string | undefined): string {
  return value?.trim() || 'local';
}

export default defineConfig({
  base: '/',
  plugins: [vue()],
  define: {
    __ACMEBOT_VERSION__: JSON.stringify(acmebotVersion),
    __ACMEBOT_COMMIT_HASH__: JSON.stringify(acmebotCommitHash),
  },
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
      // The published ESM bundle keeps the suffix data from being inlined at each use during minification.
      tldts: fileURLToPath(import.meta.resolve('tldts/dist/index.esm.min.js')),
    },
  },
  build: {
    outDir: '../wwwroot',
    emptyOutDir: true,
    sourcemap: buildSourceMap,
  },
  server: {
    port: 5173,
    proxy: apiOrigin
      ? {
          '/api': {
            target: apiOrigin,
            changeOrigin: true,
          },
        }
      : undefined,
  },
});
