import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// In development the API runs on http://localhost:5180 (backend launchSettings.json).
// Proxying /api keeps the browser on one origin, so the auth cookie stays first-party.
export default defineConfig({
  plugins: [react()],
  build: {
    // Pages are lazy routes, each its own chunk (src/app/routes.tsx). The framework goes into a
    // chunk of its own too, which stays cached until these packages change.
    rolldownOptions: {
      output: {
        codeSplitting: {
          groups: [
            {
              name: 'react',
              test: /[\\/]node_modules[\\/](react|react-dom|scheduler|react-router|@tanstack)[\\/]/,
            },
          ],
        },
      },
    },
  },
  server: {
    port: 5173,
    strictPort: true,
    proxy: {
      // ws: the board hub's WebSocket (/api/hubs/board).
      '/api': { target: 'http://localhost:5180', ws: true },
    },
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    css: false,
    // Waits inside a test may take up to 5 s each (see src/test/setup.ts).
    testTimeout: 20_000,
  },
});
