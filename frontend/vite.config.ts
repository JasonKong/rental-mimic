import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// In development the API runs on http://localhost:5180 (backend launchSettings.json).
// Proxying /api keeps the browser on one origin, so the auth cookie stays first-party.
export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    strictPort: true,
    proxy: {
      '/api': 'http://localhost:5180',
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
