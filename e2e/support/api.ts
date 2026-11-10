import { request, type APIRequestContext } from '@playwright/test';
import { apiUrl } from './env.ts';

type ClockChange = { now: string } | { advance: string | number };

async function withApi<T>(action: (api: APIRequestContext) => Promise<T>): Promise<T> {
  const api = await request.newContext({ baseURL: apiUrl });
  try {
    return await action(api);
  } finally {
    await api.dispose();
  }
}

export async function csrfToken(api: APIRequestContext): Promise<string> {
  const response = await api.get('/api/auth/antiforgery');
  if (!response.ok()) throw new Error(`antiforgery failed: ${response.status()}`);
  return ((await response.json()) as { requestToken: string }).requestToken;
}

export function readClock(): Promise<string> {
  return withApi(async (api) => {
    const response = await api.get('/api/testing/clock');
    if (!response.ok()) throw new Error(`GET testing clock failed: ${response.status()}`);
    return ((await response.json()) as { now: string }).now;
  });
}

/** Moves the API's Testing-only adjustable clock using a valid antiforgery token. */
export function setClock(change: ClockChange): Promise<string> {
  return withApi(async (api) => {
    const response = await api.post('/api/testing/clock', {
      data: change,
      headers: { 'X-CSRF-TOKEN': await csrfToken(api) },
    });
    if (!response.ok()) throw new Error(`POST testing clock failed: ${response.status()} ${await response.text()}`);
    return ((await response.json()) as { now: string }).now;
  });
}
