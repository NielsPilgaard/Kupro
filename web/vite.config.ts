/// <reference types="vitest/config" />
import tailwindcss from '@tailwindcss/vite';
import react from '@vitejs/plugin-react';
import { existsSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { defineConfig, type Plugin } from 'vite';

// Under `aspire run`, Aspire injects the API address as API_HTTPS / API_HTTP (WithReference(api)).
const apiTarget = process.env.API_HTTPS ?? process.env.API_HTTP ?? 'http://localhost:5239';

/** `/feedback/*.js` as nginx serves it, once packages/feedback is built (`bun run build` there). */
const feedbackWidget: Plugin = {
  name: 'feedback-widget',
  configureServer(server) {
    server.middlewares.use('/feedback', (req, res, next) => {
      const name = /^\/([\w.-]+\.js)(\?|$)/.exec(req.url ?? '')?.[1];
      const file = name && fileURLToPath(new URL(`../packages/feedback/dist/${name}`, import.meta.url));
      if (!file || !existsSync(file)) return next();
      res.setHeader('Content-Type', 'text/javascript');
      res.end(readFileSync(file));
    });
  },
};

export default defineConfig({
  plugins: [react(), tailwindcss(), feedbackWidget],
  server: {
    proxy: {
      // ws: the realtime hub (task 012) lives under /api too.
      '/api': { target: apiTarget, changeOrigin: true, secure: false, ws: true },
    },
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    css: false,
  },
});
