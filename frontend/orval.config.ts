import { defineConfig } from 'orval';

// Generates the typed API client from the OpenAPI document the backend build writes.
// Run `pnpm generate:api` after an API change; CI fails if src/api is not current.
// The storefront's endpoints (tags Public, M11, and Shop, M12) are left to the storefront's own client.
export default defineConfig({
  rentalMimic: {
    input: {
      target: '../openapi/rental-mimic.json',
      filters: { mode: 'exclude', tags: ['Public', 'Shop'] },
    },
    output: {
      mode: 'tags-split',
      target: 'src/api/endpoints',
      schemas: 'src/api/model',
      client: 'react-query',
      httpClient: 'fetch',
      headers: true,
      clean: true,
      formatter: 'prettier',
      override: {
        mutator: { path: 'src/app/http.ts', name: 'apiFetch' },
        fetch: { includeHttpResponseReturnType: false },
      },
    },
  },
});
