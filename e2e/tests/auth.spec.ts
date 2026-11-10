import { expect, request, test } from '@playwright/test';
import { apiUrl } from '../support/env.ts';
import { csrfToken } from '../support/api.ts';
import { loginAs, syncBrowserClock } from '../support/ui.ts';

test('demo credentials sign in community and admin users', async ({ page, browser }) => {
  await syncBrowserClock(page);
  await page.goto('/roster');
  await expect(page).toHaveURL(/\/login/);
  await expect(page.getByRole('button', { name: /Community · alice@demo\.local/ })).toBeVisible();
  await loginAs(page, 'alice');
  await expect(page.getByRole('heading', { name: 'Library roster' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Create booking', exact: true })).toBeVisible();

  const adminPage = await (await browser.newContext()).newPage();
  await loginAs(adminPage, 'admin');
  await expect(adminPage.getByRole('button', { name: 'Create booking', exact: true })).toHaveCount(0);
  await adminPage.context().close();
});

test('testing clock endpoint requires a valid antiforgery token', async () => {
  const api = await request.newContext({ baseURL: apiUrl });
  try {
    const before = await api.get('/api/testing/clock');
    expect(before.status()).toBe(200);
    const { now } = (await before.json()) as { now: string };

    const forged = await api.post('/api/testing/clock', { data: { advance: 'PT1H' } });
    expect(forged.status()).toBe(400);
    const wrongToken = await api.post('/api/testing/clock', { data: { advance: 'PT1H' }, headers: { 'X-CSRF-TOKEN': 'not-a-token' } });
    expect(wrongToken.status()).toBe(400);
    expect(((await (await api.get('/api/testing/clock')).json()) as { now: string }).now).toBe(now);

    const token = await csrfToken(api);
    const invalid = await api.post('/api/testing/clock', { data: { now, advance: 60 }, headers: { 'X-CSRF-TOKEN': token } });
    expect(invalid.status()).toBe(400);
    const unchanged = await api.post('/api/testing/clock', { data: { advance: 0 }, headers: { 'X-CSRF-TOKEN': token } });
    expect(unchanged.status()).toBe(200);
    expect(((await unchanged.json()) as { now: string }).now).toBe(now);
  } finally {
    await api.dispose();
  }
});
