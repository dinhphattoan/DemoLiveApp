import { expect, type Browser, type Locator, type Page } from '@playwright/test';
import { readClock, setClock } from './api.ts';
import type { DemoUser } from './env.ts';

/** The demo libraries used by these flows are in Asia/Ho_Chi_Minh (UTC+7, no DST). */
const zoneOffsetMs = 7 * 60 * 60 * 1000;
export const referencePattern = /BK\d{13}/;

export type LocalNow = { instant: string; date: string; hour: number };

export async function serverNow(): Promise<LocalNow> {
  const instant = await readClock();
  const local = new Date(Date.parse(instant) + zoneOffsetMs);
  return { instant, date: local.toISOString().slice(0, 10), hour: local.getUTCHours() };
}

export function addDays(date: string, days: number): string {
  const value = new Date(`${date}T00:00:00Z`);
  value.setUTCDate(value.getUTCDate() + days);
  return value.toISOString().slice(0, 10);
}

/** ISO weekday (Mon=1) label used by the weekday checkboxes. */
export function weekdayLabel(date: string): string {
  return ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'][new Date(`${date}T00:00:00Z`).getUTCDay()]!;
}

/** Instant of a Saigon local date/time. */
export function localInstant(date: string, time: string): string {
  return new Date(Date.parse(`${date}T${time}:00Z`) - zoneOffsetMs).toISOString();
}

/** Starts the browser clock at the API's test clock so client-side date logic agrees with the server. */
export async function syncBrowserClock(page: Page): Promise<void> {
  const { instant } = await serverNow();
  await page.clock.install({ time: new Date(instant) });
}

export async function moveClock(pages: Page[], now: string): Promise<void> {
  const instant = await setClock({ now });
  for (const page of pages) await page.clock.setSystemTime(new Date(instant));
}

export async function loginAs(page: Page, user: DemoUser): Promise<void> {
  await page.goto('/login');
  await page.getByRole('button', { name: new RegExp(`${user}@demo\\.local`) }).click();
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page).toHaveURL(user === 'admin' ? /\/admin\/finance/ : /\/roster/);
}

export async function signedInPage(browser: Browser, user: DemoUser): Promise<Page> {
  const context = await browser.newContext();
  const page = await context.newPage();
  await syncBrowserClock(page);
  await loginAs(page, user);
  return page;
}

export function panel(page: Page, titleId: 'create-booking-title' | 'booking-detail-title'): Locator {
  return page.locator(`[aria-labelledby="${titleId}"]`);
}

export type BookingInput = {
  book: string;
  start: string;
  end: string;
} & ({ date: string } | { from: string; to: string; weekday: string });

/** Fills the create panel (opened by the shell's Create booking action) and accepts the previewed terms. */
export async function fillCreatePanel(page: Page, input: BookingInput): Promise<Locator> {
  await page.goto('/roster');
  await page.getByRole('button', { name: 'Create booking', exact: true }).click();
  const form = panel(page, 'create-booking-title');
  await expect(form.getByRole('heading', { name: 'Create a booking' })).toBeVisible();
  const bookInput = form.getByRole('combobox', { name: 'Book' });
  await bookInput.fill(input.book.split(' · ')[0]!);
  await page.getByRole('option', { name: input.book, exact: true }).click();
  await form.getByLabel('Start time').fill(input.start);
  await form.getByLabel('End time').fill(input.end);
  if ('date' in input) {
    await form.getByLabel('Date', { exact: true }).fill(input.date);
  } else {
    await form.getByRole('radio', { name: 'Recurring' }).check();
    await form.getByLabel('Period starts').fill(input.from);
    await form.getByLabel('Period ends').fill(input.to);
    await form.getByRole('radio', { name: 'Weekly' }).check();
    await form.getByRole('checkbox', { name: input.weekday, exact: true }).check();
  }
  await expect(form.getByText(/^Terms version \d+/)).toBeVisible();
  return form;
}

export async function createBooking(page: Page, input: BookingInput): Promise<string> {
  const form = await fillCreatePanel(page, input);
  await form.getByRole('checkbox', { name: 'I agree to the displayed booking terms and prices.' }).check();
  await form.getByRole('button', { name: 'Create booking', exact: true }).click();
  const dialog = page.getByRole('dialog', { name: 'Booking saved' });
  await expect(dialog).toBeVisible();
  const reference = (await dialog.getByText(referencePattern).first().textContent())?.match(referencePattern)?.[0];
  expect(reference).toBeTruthy();
  await dialog.getByRole('button', { name: 'Back to roster' }).click();
  await expect(dialog).toBeHidden();
  return reference!;
}

/** Opens a booking through its roster chip (reference filter plus a date window). */
export async function openFromRoster(page: Page, reference: string, date: string): Promise<Locator> {
  await page.goto(`/roster?ref=${reference}&from=${date}&to=${addDays(date, 6)}`);
  await page.getByRole('button', { name: new RegExp(`^${reference}, ${date},`) }).click();
  const detail = panel(page, 'booking-detail-title');
  await expect(detail.getByRole('heading', { name: reference })).toBeVisible();
  return detail;
}

export function rosterChip(page: Page, reference: string, date: string): Locator {
  return page.getByRole('button', { name: new RegExp(`^${reference}, ${date},`) });
}
