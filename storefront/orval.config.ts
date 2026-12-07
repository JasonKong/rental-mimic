import { defineConfig } from 'orval';

// The storefront's typed client: only the public endpoints (tag Public, M11), generated from the
// OpenAPI document the backend build writes. Run `pnpm generate:api` after an API change; CI
// fails if src/api is not current.
export default defineConfig({
  storefront: {
    input: {
      target: '../openapi/rental-mimic.json',
      filters: { mode: 'include', tags: ['Public'] },
    },
    output: {
      mode: 'split',
      target: 'src/api/endpoints.ts',
      schemas: 'src/api/model',
      client: 'fetch',
      clean: true,
      formatter: 'prettier',
      override: {
        mutator: { path: 'src/lib/apiFetch.ts', name: 'apiFetch' },
      },
    },
  },
});
