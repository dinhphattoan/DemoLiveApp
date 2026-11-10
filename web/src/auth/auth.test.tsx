// @vitest-environment jsdom
import { cleanup, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { AuthProvider, hasRole, useAuth, type AuthUser } from './auth';

function SessionStatus() {
  const { status, user } = useAuth();
  return <output>{status}:{user?.email ?? 'none'}</output>;
}

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

describe('session restoration', () => {
  it('treats a 401 as anonymous and includes cookie credentials', async () => {
    const fetchMock = vi.fn(async (_input: RequestInfo | URL, _init?: RequestInit) => new Response(null, { status: 401 }));
    vi.stubGlobal('fetch', fetchMock);
    render(<AuthProvider><SessionStatus /></AuthProvider>);
    await waitFor(() => expect(screen.getByText('anonymous:none')).toBeTruthy());
    expect(fetchMock.mock.calls[0]?.[1]).toMatchObject({ credentials: 'include', cache: 'no-store' });
  });

  it('does not silently downgrade an unavailable auth service to anonymous', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => new Response(null, { status: 503 })));
    render(<AuthProvider><SessionStatus /></AuthProvider>);
    await waitFor(() => expect(screen.getByText('error:none')).toBeTruthy());
  });

  it('exposes the authenticated user and checks only the assigned exclusive role', async () => {
    const member: AuthUser = { id: 'member-id', email: 'member@example.test', name: 'Member', roles: ['Community'] };
    vi.stubGlobal('fetch', vi.fn(async () => Response.json(member)));
    render(<AuthProvider><SessionStatus /></AuthProvider>);
    await waitFor(() => expect(screen.getByText('authenticated:member@example.test')).toBeTruthy());
    expect(hasRole(member, 'Community')).toBe(true);
    expect(hasRole(member, 'Admin')).toBe(false);
  });
});
