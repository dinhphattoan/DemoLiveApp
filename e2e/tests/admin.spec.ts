import { expect, test } from '@playwright/test';
import { addDays, createBooking, fillCreatePanel, loginAs, openFromRoster, serverNow, signedInPage, syncBrowserClock } from '../support/ui.ts';

const book = 'Poetry Handbook · Saigon Central';

test('admin price change applies to new bookings only and the admin roster is read-only', async ({ page, browser }) => {
  const now = await serverNow();
  const before = addDays(now.date, 5);
  const after = addDays(now.date, 6);
  await syncBrowserClock(page);
  await loginAs(page, 'alice');
  const original = await createBooking(page, { book, start: '09:00', end: '10:00', date: before });

  const admin = await signedInPage(browser, 'admin');
  await admin.goto('/admin/rules');
  await expect(admin.getByRole('heading', { name: 'Rules & books' })).toBeVisible();
  const row = admin.locator('.admin-book-row').filter({ hasText: 'Poetry Handbook' }).filter({ hasText: 'Saigon Central' });
  while (await row.count() === 0) await admin.getByRole('button', { name: 'See more books' }).click();
  await expect(row.getByText('Current $11.25')).toBeVisible();
  await row.getByLabel('Hourly price').fill('20');
  await row.getByRole('button', { name: 'Save price' }).click();
  await expect(admin.getByText('Poetry Handbook price updated. Existing bookings keep their captured price.')).toBeVisible();
  await expect(row.getByText('Current $20.00')).toBeVisible();

  const form = await fillCreatePanel(page, { book, start: '09:00', end: '10:00', date: after });
  await expect(form).toContainText('$20.00 per occurrence');
  await form.getByRole('checkbox', { name: 'I agree to the displayed booking terms and prices.' }).check();
  await form.getByRole('button', { name: 'Create booking', exact: true }).click();
  await page.getByRole('dialog', { name: 'Booking saved' }).getByRole('button', { name: 'Back to roster' }).click();

  const originalDetail = await openFromRoster(page, original, before);
  await expect(originalDetail).toContainText('$11.25 per occurrence');

  const adminDetail = await openFromRoster(admin, original, before);
  await expect(adminDetail).toContainText('This booking belongs to another member. Details are read-only.');
  await expect(adminDetail.getByRole('button', { name: /Edit|Cancel/ })).toHaveCount(0);
  await expect(admin.getByRole('button', { name: 'Create booking', exact: true })).toHaveCount(0);
  await admin.context().close();
});
