import type { BookingDetail, BookingOccurrence, BookingOutcome } from './types';

const dayLabels = ['', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'];

export function scheduleSummary(schedule: BookingDetail['schedule']): string {
  if (schedule.type === 'SingleDate') return `Single date · ${schedule.periodStart}`;
  const every = schedule.every ?? 1;
  const interval = schedule.interval?.toLowerCase() ?? 'day';
  const plural = interval === 'daily' ? 'days' : interval === 'weekly' ? 'weeks' : 'months';
  const repeat = every === 1 ? interval : `every ${every} ${plural}`;
  const details = schedule.interval === 'Weekly'
    ? ` · ${(schedule.weekdays ?? []).map((day) => {
        const numericDay = typeof day === 'number' ? day : Number(day);
        return dayLabels[numericDay] ?? String(day);
      }).join(', ')}`
    : schedule.interval === 'Monthly'
      ? ` · day ${schedule.dayOfMonth ?? '—'}`
      : '';
  return `${repeat}${details} · ${schedule.periodStart} to ${schedule.periodEnd}`;
}

export function chargedUpcomingCount(outcomes: BookingOutcome[] | null | undefined, now = Date.now()): number {
  return (outcomes ?? []).filter((outcome) =>
    outcome.chargedAt !== null &&
    outcome.movedToBookingId === null &&
    Date.parse(outcome.startUtc) > now,
  ).length;
}

export function cancellableDates(occurrences: BookingOccurrence[]): BookingOccurrence[] {
  return occurrences.filter((occurrence) => occurrence.state === 'Upcoming');
}
