import type { TermsDto } from '../booking-create/contracts';
import type { ScheduleRule } from '../../domain/engine';

export type ScheduleInterval = 'Daily' | 'Weekly' | 'Monthly';

export type BookingOccurrence = {
  date: string;
  startTime: string;
  endTime: string;
  startUtc: string;
  endUtc: string;
  deadlineUtc: string;
  state: 'Upcoming' | 'InProgress' | 'Returned';
  charged?: boolean | null;
};

export type BookingOutcome = {
  date: string;
  frozen: boolean;
  startTime: string;
  endTime: string;
  startUtc: string;
  endUtc: string;
  chargedAt: string | null;
  chargeAmount: number | null;
  chargeLedgerEntryId: number | null;
  cancelledAt: string | null;
  cancellation: string | null;
  refundAmount: number | null;
  returnedAt: string | null;
  movedToBookingId: number | null;
  movedAt: string | null;
};

export type BookingLink = { id: number; referenceNumber: string };
export type SplitBookingLink = BookingLink & { date: string };

export type BookingDetail = {
  id: number;
  referenceNumber: string;
  bookId: number;
  bookTitle: string;
  libraryId: number;
  libraryName: string;
  timeZoneId: string;
  startTime: string;
  endTime: string;
  schedule: ScheduleRule;
  removedDates: string[];
  effectiveFrom: string | null;
  status: 'Active' | 'Cancelled' | 'Returned';
  cancelledAt: string | null;
  remark: string | null;
  createdAt: string;
  owner: { id: string; name: string };
  isMine: boolean;
  terms?: TermsDto | null;
  occurrencePrice?: number | null;
  nextOccurrences: BookingOccurrence[];
  outcomes?: BookingOutcome[] | null;
  isEditable: boolean;
  splitFrom: BookingLink | null;
  splitInto: SplitBookingLink[];
};

export type SplitBooking = {
  id: number;
  referenceNumber: string;
  date: string;
  startTime: string;
  endTime: string;
};

export type EditResult = {
  changed: boolean;
  message: string;
  booking: BookingDetail;
  splitBookings: SplitBooking[];
};
