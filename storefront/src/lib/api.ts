/** Where the storefront's server finds the .NET API. Read at request time, so one image runs anywhere. */
export function apiUrl(): string {
  return process.env.API_URL ?? 'http://localhost:5180';
}

/** The headers that tell the API a request comes from the storefront's server (see the API's ClientAddress). */
export const tokenHeader = 'X-Storefront-Token';
export const visitorHeader = 'X-Storefront-Visitor';

/** The token the storefront's server sends with its API requests; empty in development by default. */
export function apiToken(): string {
  return process.env.API_TOKEN ?? '';
}
