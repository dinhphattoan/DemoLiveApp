import { expect, test } from '@playwright/test';
import { addDays, createBooking, fillCreatePanel, loginAs, panel, rosterChip, serverNow, signedInPage, syncBrowserClock, weekdayLabel } from '../support/ui.ts';

test('weekly create, clash modal, other library, inline errors and deadline rejection', async ({ page, browser }) => {
  const now = await serverNow();
  const first = addDays(now.date, 3);
  await syncBrowserClock(page);
  await loginAs(page, 'alice');

  const reference = await createBooking(page, {
    book: 'Science Handbook · Saigon Central', start: '20:00', end: '21:00',
    from: first, to: addDays(first, 21), weekday: weekdayLabel(first),
  });
  await page.goto(`/roster?ref=${reference}&from=${first}&to=${addDays(first, 7)}`);
  await expect(rosterChip(page, reference, first)).toHaveAttribute('aria-label', /20:00 to 21:00, Booked by me, Upcoming$/);
  await expect(rosterChip(page, reference, addDays(first, 7))).toBeVisible();

  const bob = await signedInPage(browser, 'bob');
  const clashForm = await fillCreatePanel(bob, { book: 'Science Handbook · Saigon Central', start: '20:30', end: '21:30', date: first });
  await clashForm.getByRole('checkbox', { name: 'I agree to the displayed booking terms and prices.' }).check();
  await clashForm.getByRole('button', { name: 'Create booking', exact: true }).click();
  const clash = bob.getByRole('dialog', { name: 'Nothing was saved' });
  await expect(clash).toContainText('overlap another active booking');
  await expect(clash).toContainText(`Science Handbook · ${first}`);
  await expect(clash).toContainText(`Conflicts with ${reference}`);
  await clash.getByRole('button', { name: 'OK' }).click();

  const otherLibrary = await createBooking(bob, { book: 'Science Handbook · Saigon Riverside', start: '20:30', end: '21:30', date: first });
  expect(otherLibrary).not.toBe(reference);
  await bob.context().close();

  const form = await fillCreatePanel(page, { book: 'Science Handbook · Saigon Central', start: '20:00', end: '21:00', date: addDays(first, 1) });
  await form.getByLabel('End time').fill('20:00');
  await expect(form.getByLabel('Start time')).toHaveAttribute('aria-invalid', 'true');
  await form.getByLabel('End time').fill('21:00');
  await form.getByLabel('Date', { exact: true }).fill(addDays(now.date, -1));
  await expect(form.getByText('The requested date cannot be before today in the book owner’s time zone.')).toBeVisible();
  await expect(form.getByRole('button', { name: 'Create booking', exact: true })).toBeDisabled();

  const hour = String(now.hour).padStart(2, '0');
  const tomorrow = addDays(now.date, 1);
  await form.getByLabel('Start time').fill(`${hour}:00`);
  await form.getByLabel('End time').fill(`${hour}:30`);
  await form.getByLabel('Date', { exact: true }).fill(tomorrow);
  await expect(form.getByText(/1 occurrence fall inside the cancellation deadline/)).toBeVisible();
  await expect(form.getByRole('button', { name: 'Create booking', exact: true })).toBeDisabled();
  await form.getByRole('button', { name: 'Review dates' }).click();
  const deadline = page.getByRole('dialog', { name: 'Nothing was saved' });
  await expect(deadline).toContainText('inside the cancellation deadline');
  await expect(deadline).toContainText(tomorrow);
  await deadline.getByRole('button', { name: 'OK' }).click();
  await expect(panel(page, 'create-booking-title')).toBeVisible();
});
