/**
 * The host's probe (M14): the server answers. It reads nothing from the API, so a slow API does
 * not make the host restart a storefront that is fine.
 */
export function GET(): Response {
  return Response.json({ status: 'ok' }, { headers: { 'Cache-Control': 'no-store' } });
}
