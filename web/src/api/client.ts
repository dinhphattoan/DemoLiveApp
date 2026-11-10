import type { ApiProblem } from './types';

const apiBase = (import.meta.env.VITE_API_BASE_URL ?? '').replace(/\/$/, '');
const unsafeMethods = new Set(['POST', 'PUT', 'PATCH', 'DELETE']);

export class ApiError extends Error {
  readonly status: number;
  readonly code: string;
  readonly errors: Record<string, string[]>;
  readonly conflicts: ApiProblem['conflicts'];
  readonly dates: ApiProblem['dates'];
  readonly problem: ApiProblem;

  constructor(status: number, problem: ApiProblem) {
    super(problem.title ?? problem.detail ?? `Request failed (${status})`);
    this.name = 'ApiError';
    this.status = status;
    this.code = problem.code ?? 'request_failed';
    this.errors = problem.errors ?? {};
    this.conflicts = problem.conflicts;
    this.dates = problem.dates;
    this.problem = problem;
  }
}

async function antiforgeryToken(): Promise<string> {
  const response = await fetch(`${apiBase}/api/auth/antiforgery`, {
    credentials: 'include',
    cache: 'no-store',
  });
  if (!response.ok) throw new ApiError(response.status, await readProblem(response));
  const result: unknown = await response.json();
  if (
    typeof result !== 'object' ||
    result === null ||
    !('requestToken' in result) ||
    typeof result.requestToken !== 'string'
  ) {
    throw new ApiError(response.status, { title: 'The server returned an invalid antiforgery token.' });
  }
  return result.requestToken;
}

async function readProblem(response: Response): Promise<ApiProblem> {
  const body: unknown = await response.json().catch(() => ({}));
  if (typeof body !== 'object' || body === null || Array.isArray(body)) {
    return { title: response.statusText || 'Request failed.' };
  }
  const record = body as Record<string, unknown>;
  const errorsValue = record.errors;
  const errors =
    typeof errorsValue === 'object' && errorsValue !== null
      ? Object.fromEntries(
          Object.entries(errorsValue).map(([field, messages]) => [
            field,
            Array.isArray(messages) ? messages.map(String) : [String(messages)],
          ]),
        )
      : undefined;
  return {
    ...record,
    title: typeof record.title === 'string' ? record.title : undefined,
    detail: typeof record.detail === 'string' ? record.detail : undefined,
    code: typeof record.code === 'string' ? record.code : undefined,
    errors,
    conflicts: Array.isArray(record.conflicts) ? (record.conflicts as ApiProblem['conflicts']) : undefined,
    dates: Array.isArray(record.dates) ? (record.dates as ApiProblem['dates']) : undefined,
  };
}

async function request<T>(path: string, method: string, body?: unknown, signal?: AbortSignal): Promise<T> {
  const headers = new Headers({ Accept: 'application/json' });
  if (body !== undefined) headers.set('Content-Type', 'application/json');
  if (unsafeMethods.has(method)) headers.set('X-CSRF-TOKEN', await antiforgeryToken());

  const response = await fetch(`${apiBase}/api${path}`, {
    method,
    credentials: 'include',
    cache: 'no-store',
    headers,
    body: body === undefined ? undefined : JSON.stringify(body),
    signal,
  });
  if (!response.ok) throw new ApiError(response.status, await readProblem(response));
  if (response.status === 204) return undefined as T;
  return (await response.json()) as T;
}

export const api = {
  get: <T>(path: string, signal?: AbortSignal) => request<T>(path, 'GET', undefined, signal),
  post: <T>(path: string, body?: unknown, signal?: AbortSignal) => request<T>(path, 'POST', body, signal),
  put: <T>(path: string, body: unknown, signal?: AbortSignal) => request<T>(path, 'PUT', body, signal),
  patch: <T>(path: string, body: unknown, signal?: AbortSignal) => request<T>(path, 'PATCH', body, signal),
  delete: (path: string) => request<void>(path, 'DELETE'),
  refreshAntiforgery: antiforgeryToken,
};
