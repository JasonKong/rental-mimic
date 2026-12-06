import { http, HttpResponse } from 'msw';
import {
  auckland,
  categoryTree,
  hamilton,
  miniExcavator,
  productSummaryOf,
  summaryOf,
} from '../../test/fixtures';
import { server } from '../../test/server';

/** Branches, categories and the mini excavator, for the selects and the product picker. */
export function serveLookups() {
  server.use(
    http.get('/api/branches', () =>
      HttpResponse.json({
        items: [summaryOf(auckland), hamilton],
        page: 1,
        pageSize: 100,
        total: 2,
      }),
    ),
    http.get('/api/categories', () => HttpResponse.json(categoryTree)),
    http.get('/api/products', () =>
      HttpResponse.json({
        items: [productSummaryOf(miniExcavator)],
        page: 1,
        pageSize: 20,
        total: 1,
      }),
    ),
    http.get(`/api/products/${miniExcavator.id}`, () => HttpResponse.json(miniExcavator)),
  );
}

/** Records the query string of every request to `path`, answered by `answer`. */
export function record(path: string, answer: (params: URLSearchParams) => unknown) {
  const requests: URLSearchParams[] = [];
  server.use(
    http.get(path, ({ request }) => {
      const params = new URL(request.url).searchParams;
      requests.push(params);
      return HttpResponse.json(answer(params) as Record<string, unknown>);
    }),
  );
  return requests;
}

export const lastQuery = (requests: URLSearchParams[]) => Object.fromEntries(requests.at(-1) ?? []);

export const queryOf = (search: string) => Object.fromEntries(new URLSearchParams(search));
