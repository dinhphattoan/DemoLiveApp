import type { TermsDto } from './contracts';
import { resolveLocalStart, type BookingRule, type ScheduleRule } from '../../domain/engine';

export type CatalogBook = {
  id: number;
  title: string;
  author: string;
  version: string;
  libraryId: number;
  libraryName: string;
  timeZoneId: string;
  hourlyPrice: number;
  genreIds: number[];
};

export type ActiveRuleDto = {
  bookingId: number;
  bookId: number;
  referenceNumber: string;
  ownerName: string | null;
  timeZoneId: string;
  startTime: string;
  endTime: string;
  schedule: ScheduleRule;
  removedDates: string[];
  effectiveFrom: string | null;
  frozenOccurrences: {
    date: string;
    startTime: string;
    endTime: string;
    endUtc: string;
  }[];
};

export type PreviewBook = {
  bookId: number;
  bookTitle: string;
  libraryId: number;
  libraryName: string;
  timeZoneId: string;
  hourlyPrice: number;
  occurrencePrice: number;
  dateCount: number;
  firstDates: string[];
  firstDeadlineUtc: string | null;
};

export type BookingPreview = {
  terms: TermsDto;
  books: PreviewBook[];
  insideDeadline: {
    bookId: number;
    bookTitle: string;
    date: string;
    startTime: string;
    endTime: string;
    deadlineUtc: string;
  }[];
};

export type CreatedBooking = {
  id: number;
  referenceNumber: string;
  bookTitle: string;
  libraryName: string;
};

export type CreatedBookings = { bookings: CreatedBooking[] };

export function activeRuleToDomain(rule: ActiveRuleDto): BookingRule {
  const start = rule.startTime.slice(0, 5);
  const end = rule.endTime.slice(0, 5);
  const frozen = rule.frozenOccurrences.map((occurrence) => {
    const frozenStart = occurrence.startTime.slice(0, 5);
    const frozenEnd = occurrence.endTime.slice(0, 5);
    const startUtc = new Date(resolveLocalStart(occurrence.date, frozenStart, rule.timeZoneId)).toISOString();
    return {
      date: occurrence.date,
      start: frozenStart,
      end: frozenEnd,
      startUtc,
      endUtc: occurrence.endUtc,
      frozen: true,
    };
  });
  return {
    id: rule.bookingId,
    bookId: rule.bookId,
    referenceNumber: rule.referenceNumber,
    ownerName: rule.ownerName,
    status: 'Active',
    time: { start, end },
    schedule: rule.schedule,
    removedDates: rule.removedDates,
    frozen,
    effectiveFrom: rule.effectiveFrom,
    timeZoneId: rule.timeZoneId,
  };
}
