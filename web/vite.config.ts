import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import react from '@vitejs/plugin-react';
import { defineConfig } from 'vite';

const server = 'http://localhost:8100';
const web = fileURLToPath(new URL('.', import.meta.url));
// A folder with a group's own branding.ts, absolute or relative to the repository root.
const own = process.env.VROOMSERV_BRANDING ? resolve(web, '..', process.env.VROOMSERV_BRANDING) : null;

export default defineConfig(async ({ mode }) => {
  // `--mode mock` answers /api and /hubs from web/mock instead of the real server.
  const mock = mode === 'mock' ? (await import('./mock/plugin.ts')).mockApi() : null;
  // changeOrigin stays false so the server sees the same origin the browser sends.
  const proxy = mock
    ? undefined
    : {
        '/api': { target: server, changeOrigin: false },
        '/branding': { target: server, changeOrigin: false },
        '/hubs': { target: server, changeOrigin: false, ws: true },
      };
  return {
    plugins: [react(), mock],
    resolve: { alias: { '@branding': resolve(own ?? resolve(web, 'src'), 'branding.ts') } },
    // The dev server only reads files inside the project unless told otherwise.
    server: { proxy, fs: own ? { allow: [web, own] } : undefined },
    preview: { proxy },
    build: { outDir: 'dist', assetsInlineLimit: 0 },
  };
});
