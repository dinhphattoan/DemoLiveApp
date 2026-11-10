import {
  expandRaw,
  validateRule,
  type AppointmentTime,
  type ScheduleRule,
  type ValidationError,
} from '../../domain/engine';
import type { Library } from '../../pages/roster/types';

export type FormSchedule = ScheduleRule;

export function validateBookingForm(input: {
  start: string;
  end: string;
  schedule: FormSchedule;
  bookIds: number[];
  books: { id: number; libraryId: number }[];
  libraries: Library[];
  fetchedAt: number;
}): ValidationError[] {
  const time: AppointmentTime = { start: input.start, end: input.end };
  const errors = validateRule(time, input.schedule);
  if (!input.bookIds.length) errors.push({ code: 'required', field: 'bookIds', message: 'Select at least one book.' });

  const periodLength =
    (Date.parse(`${input.schedule.periodEnd}T00:00:00Z`) - Date.parse(`${input.schedule.periodStart}T00:00:00Z`)) /
    86_400_000;
  if (Number.isFinite(periodLength) && periodLength > 365) {
    errors.push({ code: 'period_too_long', field: 'period.end', message: 'The schedule may span at most 366 inclusive dates.' });
  }
  if (errors.length) return errors;

  const dates = expandRaw(input.schedule);
  const unique = new Map<string, ValidationError>();
  const selectedLibraries = new Set(
    input.bookIds
      .map((bookId) => input.books.find((book) => book.id === bookId)?.libraryId)
      .filter((libraryId): libraryId is number => libraryId !== undefined),
  );
  const elapsed = Math.max(0, Date.now() - input.fetchedAt);
  for (const libraryId of selectedLibraries) {
    const library = input.libraries.find((item) => item.id === libraryId);
    if (!library?.nowLocal) continue;
    const ownerNow = new Date(Date.parse(`${library.nowLocal}Z`) + elapsed);
    const ownerDate = ownerNow.toISOString().slice(0, 10);
    const ownerMinutes = ownerNow.getUTCHours() * 60 + ownerNow.getUTCMinutes();
    if (input.schedule.periodStart < ownerDate) {
      const field = input.schedule.type === 'SingleDate' ? 'date' : 'period.start';
      unique.set(`${field}:date_in_past`, {
        code: 'date_in_past',
        field,
        message: 'The requested date cannot be before today in the book owner’s time zone.',
      });
    }
    if (dates.some((date) => date < ownerDate || (date === ownerDate && time.start <= `${String(Math.floor(ownerMinutes / 60)).padStart(2, '0')}:${String(ownerMinutes % 60).padStart(2, '0')}`))) {
      unique.set('time.start:time_in_past', {
        code: 'time_in_past',
        field: 'time.start',
        message: 'A requested start time is in the past in the book owner’s time zone.',
      });
    }
  }
  errors.push(...unique.values());
  return errors;
}

export function errorsByField(errors: ValidationError[]): Record<string, string> {
  const grouped = new Map<string, string[]>();
  for (const item of errors) {
    grouped.set(item.field, [...(grouped.get(item.field) ?? []), item.message]);
  }
  return Object.fromEntries([...grouped].map(([field, messages]) => [field, messages.join(' ')]));
}
