import { expect, test } from '@playwright/test';
import { addDays, createBooking, loginAs, openFromRoster, rosterChip, serverNow, signedInPage, syncBrowserClock, weekdayLabel } from '../support/ui.ts';

function mediumDate(date: string): string {
  return new Intl.DateTimeFormat('en-US', { dateStyle: 'medium', timeZone: 'UTC' }).format(new Date(`${date}T00:00:00Z`));
}

test('edit the weekly time, cancel one date and rebook the freed slot', async ({ page, browser }) => {
  const now = await serverNow();
  const first = addDays(now.date, 3);
  const second = addDays(first, 7);
  await syncBrowserClock(page);
  await loginAs(page, 'alice');
  const reference = await createBooking(page, {
    book: 'History Handbook · Saigon Central', start: '18:00', end: '19:00',
    from: first, to: addDays(first, 21), weekday: weekdayLabel(first),
  });

  const detail = await openFromRoster(page, reference, first);
  await detail.getByRole('button', { name: 'Edit time' }).click();
  const edit = page.getByRole('dialog', { name: 'Edit appointment time' });
  await edit.getByLabel('Start time').fill('18:30');
  await edit.getByLabel('End time').fill('20:00');
  await edit.getByRole('button', { name: 'Save changes' }).click();
  await page.getByRole('dialog', { name: 'Saved' }).getByRole('button', { name: 'OK' }).click();
  await expect(detail).toContainText('Time · 18:30–20:00');
  await expect(detail.getByRole('heading', { name: reference })).toBeVisible();

  await detail.getByRole('button', { name: 'Cancel one date' }).click();
  const cancel = page.getByRole('dialog', { name: 'Cancel one date' });
  await cancel.getByRole('combobox').click();
  await page.getByRole('option', { name: `${mediumDate(second)} · 18:30–20:00` }).click();
  await cancel.getByRole('button', { name: 'Review cancellation' }).click();
  await page.getByRole('dialog', { name: 'Confirm date cancellation' }).getByRole('button', { name: 'Confirm cancellation' }).click();
  await page.getByRole('dialog', { name: 'Saved' }).getByRole('button', { name: 'OK' }).click();
  await expect(detail).toContainText(`Removed dates · ${second}`);

  await page.goto(`/roster?ref=${reference}&from=${first}&to=${addDays(first, 14)}`);
  await expect(rosterChip(page, reference, first)).toHaveAttribute('aria-label', /18:30 to 20:00/);
  await expect(rosterChip(page, reference, second)).toHaveCount(0);
  await expect(rosterChip(page, reference, addDays(second, 7))).toBeVisible();

  const bob = await signedInPage(browser, 'bob');
  const freed = await createBooking(bob, { book: 'History Handbook · Saigon Central', start: '18:30', end: '20:00', date: second });
  await bob.goto(`/roster?ref=${freed}&from=${second}&to=${second}`);
  await expect(rosterChip(bob, freed, second)).toHaveAttribute('aria-label', /Booked by me/);
  await bob.context().close();
});
