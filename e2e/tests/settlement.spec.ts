import { expect, test } from '@playwright/test';
import { addDays, createBooking, localInstant, loginAs, moveClock, openFromRoster, referencePattern, rosterChip, serverNow, syncBrowserClock, weekdayLabel } from '../support/ui.ts';

function mediumDate(date: string): string {
  return new Intl.DateTimeFormat('en-US', { dateStyle: 'medium', timeZone: 'UTC' }).format(new Date(`${date}T00:00:00Z`));
}

test('deadline charge, charged-occurrence split, late cancel refund and automatic return', async ({ page }) => {
  const now = await serverNow();
  const first = addDays(now.date, 2);
  const next = addDays(first, 7);
  await syncBrowserClock(page);
  await loginAs(page, 'alice');
  const reference = await createBooking(page, {
    book: 'Art Handbook · Saigon Central', start: '12:00', end: '13:00',
    from: first, to: addDays(first, 21), weekday: weekdayLabel(first),
  });

  // One hour after the first occurrence's 24-hour deadline: settlement charges it on read.
  await moveClock([page], localInstant(addDays(first, -1), '13:00'));
  await page.goto('/balance');
  const charges = page.locator('.balance-section').filter({ hasText: 'Charges' });
  await expect(charges).toContainText(`${reference} · ${mediumDate(first)}`);
  await expect(charges).toContainText('$7.50');

  const detail = await openFromRoster(page, reference, first);
  await expect(detail.locator('.detail-occurrence').filter({ hasText: first })).toContainText('Charged');
  await detail.getByRole('button', { name: 'Edit time' }).click();
  const edit = page.getByRole('dialog', { name: 'Edit appointment time' });
  await expect(edit).toContainText('1 charged date will be split into separate fixed bookings.');
  await edit.getByLabel('Start time').fill('14:00');
  await edit.getByLabel('End time').fill('15:00');
  await edit.getByRole('button', { name: 'Save changes' }).click();
  await page.getByRole('dialog', { name: 'Confirm booking change' }).getByRole('button', { name: 'Continue' }).click();
  const saved = page.getByRole('dialog', { name: 'Saved' });
  const splitLink = saved.getByRole('button', { name: new RegExp(`^BK\\d{13} · ${first}$`) });
  const split = (await splitLink.textContent())?.match(referencePattern)?.[0];
  expect(split).toBeTruthy();
  expect(split).not.toBe(reference);

  await splitLink.click();
  await expect(detail.getByRole('heading', { name: split! })).toBeVisible();
  await expect(detail).toContainText('Fixed (charged)');
  await expect(detail.getByRole('button', { name: 'Edit', exact: true })).toBeDisabled();
  await detail.getByRole('button', { name: `Split from ${reference}` }).click();
  await expect(detail.getByRole('heading', { name: reference })).toBeVisible();
  await expect(detail).toContainText('Time · 14:00–15:00');
  await expect(detail.getByRole('button', { name: `Split into ${split} · ${first}` })).toBeVisible();

  await page.goto(`/roster?ref=${reference}&from=${first}&to=${next}`);
  await expect(rosterChip(page, reference, next)).toHaveAttribute('aria-label', /14:00 to 15:00/);
  await expect(rosterChip(page, reference, first)).toHaveCount(0);
  await page.goto(`/roster?ref=${split}&from=${first}&to=${first}`);
  await expect(rosterChip(page, split!, first)).toHaveAttribute('aria-label', /12:00 to 13:00/);

  // Late cancellation of the charged split row starts a 50% refund that completes after 48 hours.
  const splitDetail = await openFromRoster(page, split!, first);
  await splitDetail.getByRole('button', { name: 'Cancel one date' }).click();
  const cancel = page.getByRole('dialog', { name: 'Cancel one date' });
  await cancel.getByRole('combobox').click();
  await page.getByRole('option', { name: `${mediumDate(first)} · 12:00–13:00` }).click();
  await expect(cancel).toContainText('past its cancellation deadline');
  await cancel.getByRole('button', { name: 'Review cancellation' }).click();
  await page.getByRole('dialog', { name: 'Confirm date cancellation' }).getByRole('button', { name: 'Confirm cancellation' }).click();
  await page.getByRole('dialog', { name: 'Saved' }).getByRole('button', { name: 'OK' }).click();

  await page.goto('/balance');
  const refunds = page.locator('.balance-section').filter({ hasText: 'Refunds in progress' });
  await expect(refunds).toContainText(`$3.75 refund · ${split}`);
  await expect(refunds.getByText(/^Completes /)).toBeVisible();

  // After the next occurrence ends, settlement marks it Returned automatically.
  await moveClock([page], localInstant(next, '15:05'));
  await page.goto(`/roster?ref=${reference}&from=${next}&to=${next}`);
  await expect(rosterChip(page, reference, next)).toHaveAttribute('aria-label', /, Returned$/);
});
