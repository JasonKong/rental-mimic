/**
 * The one HTTP function the generated client in src/api calls. It sends the session cookie,
 * returns the parsed JSON body, and turns any error response into an ApiError that holds the
 * ProblemDetails the API sent.
 */

/** An RFC 9457 problem as the API sends it, always with a code. */
export interface Problem {
  status: number;
  code: string;
  title?: string | null;
  detail?: string | null;
  /** Field errors for VALIDATION_FAILED, keyed by camelCase field path such as `days[0].closesAt`. */
  errors?: Record<string, string[]>;
}

export class ApiError extends Error {
  readonly problem: Problem;

  constructor(problem: Problem) {
    super(problem.title ?? `The request failed with status ${problem.status}.`);
    this.name = 'ApiError';
    this.problem = problem;
  }

  get status(): number {
    return this.problem.status;
  }

  get code(): string {
    return this.problem.code;
  }

  get fieldErrors(): Record<string, string[]> {
    return this.problem.errors ?? {};
  }
}

export async function apiFetch<T>(url: string, init: RequestInit = {}): Promise<T> {
  const headers = new Headers(init.headers);
  headers.set('Accept', 'application/json, application/problem+json');
  // Resolve against the page, so a relative path works in the browser and in jsdom tests alike.
  const response = await fetch(new URL(url, window.location.href), {
    ...init,
    headers,
    credentials: 'same-origin',
  });
  if (!response.ok) {
    throw new ApiError(await readProblem(response));
  }

  const text = await response.text();
  return (text === '' ? undefined : JSON.parse(text)) as T;
}

async function readProblem(response: Response): Promise<Problem> {
  const fallback: Problem = { status: response.status, code: 'UNKNOWN', title: null };
  try {
    const body = (await response.json()) as Partial<Problem>;
    return typeof body.code === 'string'
      ? { ...body, status: response.status, code: body.code }
      : fallback;
  } catch {
    return fallback;
  }
}

/** What the generated hooks report as their error: always an ApiError, whatever the response body type. */
// eslint-disable-next-line @typescript-eslint/no-unused-vars -- orval passes the body type; every error is an ApiError.
export type ErrorType<_Body> = ApiError;
