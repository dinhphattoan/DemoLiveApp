import { afterEach, describe, expect, it, vi } from 'vitest';
import { ApiError, api } from './client';

afterEach(() => vi.unstubAllGlobals());

describe('credentialed antiforgery API client', () => {
  it('obtains a fresh request token for each unsafe request and parses clash conflicts', async () => {
    const calls: { input: RequestInfo | URL; init?: RequestInit }[] = [];
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      calls.push({ input, init });
      if (String(input).endsWith('/api/auth/antiforgery')) return Response.json({ requestToken: 'one-use-token' });
      return Response.json({
        status: 409,
        title: 'The requested dates conflict.',
        code: 'clash',
        saved: false,
        conflicts: [{
          bookId: 14,
          bookTitle: 'Shared Horizons',
          date: '2026-11-20',
          startTime: '14:00:00',
          endTime: '15:00:00',
          otherReferenceNumber: 'BK2026112000001',
          otherUserName: 'Another reader',
        }],
      }, { status: 409 });
    }));

    await expect(api.post('/bookings', { bookIds: [14] })).rejects.toMatchObject({
      status: 409,
      code: 'clash',
      conflicts: [{ otherReferenceNumber: 'BK2026112000001' }],
    });
    await expect(api.put('/profile', { name: 'Reader' })).rejects.toBeInstanceOf(ApiError);
    const mutations = calls.filter((entry) => entry.init?.method === 'POST' || entry.init?.method === 'PUT');
    expect(mutations).toHaveLength(2);
    expect(mutations[0]?.init?.credentials).toBe('include');
    expect(new Headers(mutations[0]?.init?.headers).get('X-CSRF-TOKEN')).toBe('one-use-token');
    expect(calls.filter((entry) => String(entry.input).endsWith('/api/auth/antiforgery'))).toHaveLength(2);
  });

  it('preserves field errors and every offending deadline date from ProblemDetails', async () => {
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) =>
      String(input).endsWith('/api/auth/antiforgery')
        ? Response.json({ requestToken: 'request-token' })
        : Response.json({
            status: 400,
            title: 'Validation failed.',
            code: 'inside_cancellation_deadline',
            errors: { dates: ['Choose a later date.'] },
            dates: [{ bookId: 3, date: '2026-11-20', deadlineUtc: '2026-11-19T10:00:00Z' }],
          }, { status: 400 }),
    ));

    await expect(api.post('/bookings/preview', {})).rejects.toMatchObject({
      status: 400,
      code: 'inside_cancellation_deadline',
      errors: { dates: ['Choose a later date.'] },
      dates: [{ bookId: 3, date: '2026-11-20' }],
    });
  });
});
