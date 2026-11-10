import { describe, expect, it } from 'vitest';
import { cancellableDates, chargedUpcomingCount, scheduleSummary } from './helpers';
import type { BookingDetail, BookingOccurrence, BookingOutcome } from './types';

const schedule: BookingDetail['schedule'] = {
  type: 'Recurrence',
  periodStart: '2026-11-17',
  periodEnd: '2026-12-17',
  interval: 'Weekly',
  every: 2,
  weekdays: [1, 3],
};

describe('booking detail policies', () => {
  it('describes the complete stored rule rather than a single occurrence', () => {
    expect(scheduleSummary(schedule)).toBe('every 2 weeks · Monday, Wednesday · 2026-11-17 to 2026-12-17');
    expect(scheduleSummary({ type: 'SingleDate', periodStart: '2026-11-17', periodEnd: '2026-11-17' }))
      .toBe('Single date · 2026-11-17');
  });

  it('warns only about charged, not-started occurrences that will split', () => {
    const outcomes: BookingOutcome[] = [
      { date: '2026-11-20', frozen: false, startTime: '10:00', endTime: '11:00', startUtc: '2026-11-20T10:00:00Z', endUtc: '2026-11-20T11:00:00Z', chargedAt: '2026-11-19T10:00:00Z', chargeAmount: 5, chargeLedgerEntryId: 1, cancelledAt: null, cancellation: null, refundAmount: null, returnedAt: null, movedToBookingId: null, movedAt: null },
      { date: '2026-11-21', frozen: false, startTime: '10:00', endTime: '11:00', startUtc: '2026-11-21T10:00:00Z', endUtc: '2026-11-21T11:00:00Z', chargedAt: '2026-11-20T10:00:00Z', chargeAmount: 5, chargeLedgerEntryId: 2, cancelledAt: null, cancellation: null, refundAmount: null, returnedAt: null, movedToBookingId: 88, movedAt: '2026-11-20T12:00:00Z' },
      { date: '2026-11-19', frozen: false, startTime: '08:00', endTime: '09:00', startUtc: '2026-11-19T08:00:00Z', endUtc: '2026-11-19T09:00:00Z', chargedAt: '2026-11-18T08:00:00Z', chargeAmount: 5, chargeLedgerEntryId: 3, cancelledAt: null, cancellation: null, refundAmount: null, returnedAt: null, movedToBookingId: null, movedAt: null },
    ];
    expect(chargedUpcomingCount(outcomes, Date.parse('2026-11-19T09:00:00Z'))).toBe(1);
  });

  it('offers cancellation only for not-yet-started dates', () => {
    const occurrences: BookingOccurrence[] = [
      { date: '2026-11-20', startTime: '10:00', endTime: '11:00', startUtc: '2026-11-20T10:00:00Z', endUtc: '2026-11-20T11:00:00Z', deadlineUtc: '2026-11-19T10:00:00Z', state: 'Upcoming' },
      { date: '2026-11-19', startTime: '10:00', endTime: '11:00', startUtc: '2026-11-19T10:00:00Z', endUtc: '2026-11-19T11:00:00Z', deadlineUtc: '2026-11-18T10:00:00Z', state: 'InProgress' },
    ];
    expect(cancellableDates(occurrences).map((item) => item.date)).toEqual(['2026-11-20']);
  });
});
