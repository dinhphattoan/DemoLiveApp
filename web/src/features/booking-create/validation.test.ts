import { describe, expect, it } from 'vitest';
import { errorsByField, validateBookingForm } from './validation';
import type { Library } from '../../pages/roster/types';

const libraries: Library[] = [
  { id: 1, name: 'Central Library', timeZoneId: 'Asia/Ho_Chi_Minh', nowLocal: '2026-11-17T14:00:00', branchIds: [1] },
];

describe('create-booking validation', () => {
  it('requires a book, valid times and complete schedule fields', () => {
    const errors = validateBookingForm({
      start: '',
      end: '',
      schedule: { type: 'Recurrence', periodStart: '2026-11-20', periodEnd: '2026-11-30', interval: 'Weekly', every: 1, weekdays: [] },
      bookIds: [],
      books: [],
      libraries,
      fetchedAt: Date.now(),
    });
    expect(errors.map(({ field }) => field)).toEqual(expect.arrayContaining(['time.start', 'time.end', 'schedule.weekdays', 'bookIds']));
  });

  it('flags past local date and time using owner-zone clock, without browser-zone conversion', () => {
    const errors = validateBookingForm({
      start: '13:00',
      end: '14:00',
      schedule: { type: 'SingleDate', periodStart: '2026-11-17', periodEnd: '2026-11-17' },
      bookIds: [1],
      books: [{ id: 1, libraryId: 1 }],
      libraries,
      fetchedAt: Date.now(),
    });
    expect(errors.map(({ field, code }) => `${field}:${code}`)).toEqual(
      expect.arrayContaining(['time.start:time_in_past']),
    );
  });

  it('enforces the inclusive 366-day maximum and maps per-field helper errors', () => {
    const errors = validateBookingForm({
      start: '14:00',
      end: '15:00',
      schedule: { type: 'Recurrence', periodStart: '2026-01-01', periodEnd: '2027-01-02', interval: 'Daily', every: 1 },
      bookIds: [1],
      books: [{ id: 1, libraryId: 1 }],
      libraries,
      fetchedAt: Date.now(),
    });
    const mapped = errorsByField(errors);
    expect(mapped['period.end']).toContain('366');
  });
  it('shows a friendly sentence instead of a raw code when start is not before end', () => {
    const errors = validateBookingForm({
      start: '14:00',
      end: '14:00',
      schedule: { type: 'SingleDate', periodStart: '2027-01-05', periodEnd: '2027-01-05' },
      bookIds: [1],
      books: [{ id: 1, libraryId: 1 }],
      libraries,
      fetchedAt: Date.now(),
    });
    expect(errorsByField(errors)['time.start']).toBe('The start time must be earlier than the end time.');
  });
});