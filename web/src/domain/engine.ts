export type ScheduleType = 'SingleDate' | 'Recurrence';
export type Interval = 'Daily' | 'Weekly' | 'Monthly';
export type ScheduleRule = {
  type: ScheduleType;
  periodStart: string;
  periodEnd: string;
  interval?: Interval | null;
  every?: number | null;
  weekdays?: (number | string)[] | null;
  dayOfMonth?: number | null;
};
export type AppointmentTime = { start: string; end: string };
export type ValidationError = { code: string; field: string; message: string };
export type Occurrence = {
  date: string;
  start: string;
  end: string;
  startUtc: string;
  endUtc: string;
  frozen?: boolean;
};
export type BookingRule = {
  id: number;
  bookId: number;
  referenceNumber: string;
  ownerName?: string | null;
  status: 'Active' | 'Cancelled' | 'Returned';
  time: AppointmentTime;
  schedule: ScheduleRule;
  removedDates?: string[];
  frozen?: Occurrence[];
  movedDates?: string[];
  effectiveFrom?: string | null;
  timeZoneId?: string;
};
export type Clash = {
  date: string;
  startTime: string;
  endTime: string;
  otherBookingId: number;
  otherReferenceNumber: string;
  otherUserName?: string | null;
};

const validationMessages: Readonly<Record<string, string>> = {
  crosses_midnight: 'The end time must be later on the same day; bookings cannot cross midnight.',
  date_in_past: 'The date cannot be in the past.',
  date_out_of_range: 'The date is outside the allowed range.',
  day_of_month_range: 'Choose a day of the month from 1 to 31.',
  deadline_negative: 'The cancellation deadline cannot be negative.',
  end_midnight_not_allowed: 'The end time cannot be midnight (00:00).',
  every_integer: 'The repeat interval must be a whole number.',
  every_min_1: 'The repeat interval must be at least 1.',
  expands_to_nothing: 'This schedule does not produce any dates in the selected period.',
  invalid_date: 'Enter a valid date.',
  invalid_duration: 'The booking duration is not valid.',
  invalid_recurrence_interval: 'Choose daily, weekly or monthly.',
  invalid_schedule_type: 'Choose a single date or a recurring schedule.',
  invalid_time: 'Enter a valid time (HH:mm).',
  invalid_time_zone: 'The time zone is not valid.',
  negative_price: 'The price cannot be negative.',
  percent_range: 'The percentage must be between 0 and 100.',
  period_inverted: 'The start date must be on or before the end date.',
  required: 'This field is required.',
  single_date_period: 'A single-date booking must start and end on the same date.',
  start_not_before_end: 'The start time must be earlier than the end time.',
  time_in_past: 'The start time cannot be in the past.',
  weekday_invalid: 'Choose valid weekdays.',
  weekday_required: 'Choose at least one weekday.',
};

export const validationMessage = (code: string): string => validationMessages[code] ?? 'This value is not valid.';

const error = (code: string, field: string, message = validationMessage(code)): ValidationError => ({ code, field, message });
const dateOrdinal = (date: string): number => Date.parse(`${date}T00:00:00Z`) / 86_400_000;
const ordinalDate = (ordinal: number): string => new Date(ordinal * 86_400_000).toISOString().slice(0, 10);
const compareDate = (a: string, b: string): number => a.localeCompare(b);
const dateParts = (date: string): [number, number, number] => date.split('-').map(Number) as [number, number, number];
const validDate = (date: string): boolean => {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(date)) return false;
  const [year, month, day] = dateParts(date);
  const value = new Date(0);
  value.setUTCFullYear(year, month - 1, day);
  value.setUTCHours(0, 0, 0, 0);
  return value.toISOString().slice(0, 10) === date;
};

export function validateTime(time: AppointmentTime | null | undefined): ValidationError[] {
  const errors: ValidationError[] = [];
  if (!time?.start) errors.push(error('required', 'time.start'));
  if (!time?.end) errors.push(error('required', 'time.end'));
  if (!time?.start || !time.end) return errors;
  if (!/^(?:[01]\d|2[0-3]):[0-5]\d$/.test(time.start)) errors.push(error('invalid_time', 'time.start'));
  if (!/^(?:[01]\d|2[0-3]):[0-5]\d$/.test(time.end)) errors.push(error('invalid_time', 'time.end'));
  if (errors.length) return errors;
  if (time.end === '00:00') errors.push(error('end_midnight_not_allowed', 'time.end'));
  if (time.end < time.start) errors.push(error('crosses_midnight', 'time.end'));
  else if (time.start >= time.end) errors.push(error('start_not_before_end', 'time.start'));
  return errors;
}

export function validateSchedule(schedule: ScheduleRule | null | undefined): ValidationError[] {
  if (!schedule) return [error('required', 'schedule')];
  const errors: ValidationError[] = [];
  const startField = schedule.type === 'SingleDate' ? 'date' : 'period.start';
  if (!schedule.periodStart) errors.push(error('required', startField));
  else if (!validDate(schedule.periodStart)) errors.push(error('invalid_date', startField));
  if (!schedule.periodEnd) errors.push(error('required', schedule.type === 'SingleDate' ? 'date' : 'period.end'));
  else if (!validDate(schedule.periodEnd)) errors.push(error('invalid_date', schedule.type === 'SingleDate' ? 'date' : 'period.end'));
  if (errors.length) return errors;
  if (schedule.periodStart > schedule.periodEnd) errors.push(error('period_inverted', 'period.start'));
  if (!['SingleDate', 'Recurrence'].includes(schedule.type)) {
    errors.push(error('invalid_schedule_type', 'schedule.type'));
    return errors;
  }
  if (schedule.type === 'SingleDate') {
    if (schedule.periodStart !== schedule.periodEnd) errors.push(error('single_date_period', 'period.end'));
    return errors;
  }
  if (schedule.every == null) errors.push(error('required', 'schedule.every'));
  else if (schedule.every < 1) errors.push(error('every_min_1', 'schedule.every'));
  else if (!Number.isInteger(schedule.every)) errors.push(error('every_integer', 'schedule.every'));
  if (!schedule.interval) {
    errors.push(error('required', 'schedule.interval'));
    return errors;
  }
  if (!['Daily', 'Weekly', 'Monthly'].includes(schedule.interval)) {
    errors.push(error('invalid_recurrence_interval', 'schedule.interval'));
    return errors;
  }
  if (schedule.interval === 'Weekly') {
    if (!schedule.weekdays?.length) errors.push(error('weekday_required', 'schedule.weekdays'));
    else if (schedule.weekdays.some((day) =>
      typeof day === 'string' ? !weekdayNames.includes(day) : !Number.isInteger(day) || day < 1 || day > 7,
    )) {
      errors.push(error('weekday_invalid', 'schedule.weekdays'));
    }
  }
  if (schedule.interval === 'Monthly') {
    if (schedule.dayOfMonth == null) errors.push(error('required', 'schedule.dayOfMonth'));
    else if (!Number.isInteger(schedule.dayOfMonth) || schedule.dayOfMonth < 1 || schedule.dayOfMonth > 31) {
      errors.push(error('day_of_month_range', 'schedule.dayOfMonth'));
    }
  }
  return errors;
}

function daysInMonth(year: number, month: number): number {
  const value = new Date(0);
  value.setUTCFullYear(year, month, 0);
  return value.getUTCDate();
}

function expandWeekly(schedule: ScheduleRule, first: string, last: string): string[] {
  const interval = schedule.every ?? 1;
  const weekdays = new Set((schedule.weekdays ?? []).map((day) => typeof day === 'string' ? weekdayNames.indexOf(day) : day));
  const anchorOrdinal = dateOrdinal(schedule.periodStart);
  const anchorWeek = anchorOrdinal - ((isoWeekday(schedule.periodStart) + 6) % 7);
  const from = dateOrdinal(first);
  const to = dateOrdinal(last);
  const dates: string[] = [];
  for (let ordinal = from; ordinal <= to; ordinal += 1) {
    const weekStart = ordinal - ((new Date(ordinal * 86_400_000).getUTCDay() + 6) % 7);
    const week = Math.floor((weekStart - anchorWeek) / 7);
    if (week >= 0 && week % interval === 0 && weekdays.has(((new Date(ordinal * 86_400_000).getUTCDay() + 6) % 7) + 1)) {
      dates.push(ordinalDate(ordinal));
    }
  }
  return dates;
}

const weekdayNames = ['', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'];
const isoWeekday = (date: string): number => {
  const parsed = new Date(`${date}T00:00:00Z`);
  return ((parsed.getUTCDay() + 6) % 7) + 1;
};

export function expandRaw(
  schedule: ScheduleRule,
  window?: { start: string; end: string },
): string[] {
  const validation = validateSchedule(schedule);
  if (validation.length) throw new DomainValidationError(validation);
  const first = window && window.start > schedule.periodStart ? window.start : schedule.periodStart;
  const last = window && window.end < schedule.periodEnd ? window.end : schedule.periodEnd;
  if (first > last) return [];
  if (schedule.type === 'SingleDate') {
    return schedule.periodStart >= first && schedule.periodStart <= last ? [schedule.periodStart] : [];
  }
  const every = schedule.every ?? 1;
  if (schedule.interval === 'Daily') {
    const anchor = dateOrdinal(schedule.periodStart);
    let ordinal = dateOrdinal(first);
    const remainder = ((ordinal - anchor) % every + every) % every;
    if (remainder !== 0) ordinal += every - remainder;
    const dates: string[] = [];
    for (; ordinal <= dateOrdinal(last); ordinal += every) dates.push(ordinalDate(ordinal));
    return dates;
  }
  if (schedule.interval === 'Weekly') return expandWeekly(schedule, first, last);
  const [anchorYear, anchorMonth] = dateParts(schedule.periodStart);
  const [fromYear, fromMonth] = dateParts(first);
  const anchorMonthIndex = anchorYear * 12 + anchorMonth - 1;
  const fromMonthIndex = fromYear * 12 + fromMonth - 1;
  let monthIndex = Math.max(anchorMonthIndex, fromMonthIndex);
  const offset = ((monthIndex - anchorMonthIndex) % every + every) % every;
  if (offset) monthIndex += every - offset;
  const dates: string[] = [];
  const [lastYear, lastMonth] = dateParts(last);
  while (monthIndex <= lastYear * 12 + lastMonth - 1) {
    const year = Math.floor(monthIndex / 12);
    const month = (monthIndex % 12) + 1;
    const day = schedule.dayOfMonth ?? 1;
    if (day <= daysInMonth(year, month)) {
      const monthDate = `${String(year).padStart(4, '0')}-${String(month).padStart(2, '0')}-${String(day).padStart(2, '0')}`;
      if (monthDate >= first && monthDate <= last) dates.push(monthDate);
    }
    monthIndex += every;
  }
  return dates;
}

export function generatedDates(input: {
  schedule: ScheduleRule;
  removedDates?: string[];
  frozenDates?: string[];
  movedDates?: string[];
  window?: { start: string; end: string };
}): string[] {
  const removed = new Set(input.removedDates ?? []);
  const frozen = new Set(input.frozenDates ?? []);
  const moved = new Set(input.movedDates ?? []);
  return expandRaw(input.schedule, input.window).filter(
    (date) => !removed.has(date) && !frozen.has(date) && !moved.has(date),
  );
}

export class DomainValidationError extends Error {
  readonly errors: ValidationError[];

  constructor(errors: ValidationError[]) {
    super(errors.map((item) => `${item.field}:${item.code}`).join(', '));
    this.name = 'DomainValidationError';
    this.errors = errors;
  }
}

export function validateRule(
  time: AppointmentTime | null | undefined,
  schedule: ScheduleRule | null | undefined,
): ValidationError[] {
  const errors = [...validateTime(time), ...validateSchedule(schedule)];
  if (!schedule || errors.length) return errors;
  if (expandRaw(schedule).length === 0) errors.push(error('expands_to_nothing', 'schedule'));
  return errors;
}

function decimalRatio(value: string): { numerator: bigint; denominator: bigint } {
  if (!/^-?\d+(?:\.\d+)?$/.test(value)) throw new Error('Invalid decimal amount.');
  const negative = value.startsWith('-');
  const unsigned = negative ? value.slice(1) : value;
  const [whole, fraction = ''] = unsigned.split('.');
  const denominator = 10n ** BigInt(fraction.length);
  const numerator = BigInt(whole) * denominator + BigInt(fraction || '0');
  return { numerator: negative ? -numerator : numerator, denominator };
}

function roundHalfUp(numerator: bigint, denominator: bigint): bigint {
  const sign = numerator < 0n ? -1n : 1n;
  const absolute = numerator < 0n ? -numerator : numerator;
  return sign * ((absolute * 2n + denominator) / (2n * denominator));
}

export function toCents(amount: string): bigint {
  const value = decimalRatio(amount);
  return roundHalfUp(value.numerator * 100n, value.denominator);
}

export function formatCents(cents: bigint): string {
  const negative = cents < 0n;
  const absolute = negative ? -cents : cents;
  return `${negative ? '-' : ''}${absolute / 100n}.${String(absolute % 100n).padStart(2, '0')}`;
}

export function priceForMinutes(hourlyPrice: string, minutes: number): string {
  const hourly = decimalRatio(hourlyPrice);
  if (hourly.numerator < 0n) throw new DomainValidationError([error('negative_price', 'hourlyPrice')]);
  if (!Number.isInteger(minutes) || minutes < 0) throw new DomainValidationError([error('invalid_duration', 'time')]);
  const cents = roundHalfUp(hourly.numerator * BigInt(minutes) * 100n, hourly.denominator * 60n);
  return formatCents(cents);
}

export function refundAmount(charge: string, percent: number): string {
  const chargeCents = toCents(charge);
  if (chargeCents < 0n) throw new DomainValidationError([error('negative_price', 'chargeAmount')]);
  if (!Number.isInteger(percent) || percent < 0 || percent > 100) {
    throw new DomainValidationError([error('percent_range', 'refundPercent')]);
  }
  return formatCents(roundHalfUp(chargeCents * BigInt(percent), 100n));
}

function makeUtc(year: number, month: number, day: number, hour: number, minute: number): number {
  const date = new Date(0);
  date.setUTCFullYear(year, month - 1, day);
  date.setUTCHours(hour, minute, 0, 0);
  return date.getTime();
}

function localParts(timestamp: number, zone: string): [number, number, number, number, number] {
  const parts = new Intl.DateTimeFormat('en-US', {
    timeZone: zone,
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    hourCycle: 'h23',
  }).formatToParts(new Date(timestamp));
  const part = (type: Intl.DateTimeFormatPartTypes): number => Number(parts.find((value) => value.type === type)?.value);
  return [part('year'), part('month'), part('day'), part('hour'), part('minute')];
}

function pseudoLocalTimestamp(timestamp: number, zone: string): number {
  const [year, month, day, hour, minute] = localParts(timestamp, zone);
  return makeUtc(year, month, day, hour, minute);
}

function zoneOffset(timestamp: number, zone: string): number {
  return pseudoLocalTimestamp(timestamp, zone) - Math.floor(timestamp / 60_000) * 60_000;
}

export function resolveLocalStart(date: string, time: string, zone: string): number {
  let formatter: Intl.DateTimeFormat;
  try {
    if (!zone.includes('/')) throw new RangeError();
    formatter = new Intl.DateTimeFormat('en-US', { timeZone: zone });
  } catch {
    throw new DomainValidationError([error('invalid_time_zone', 'timeZoneId')]);
  }
  void formatter;
  const [year, month, day] = dateParts(date);
  const [hour, minute] = time.split(':').map(Number);
  const desired = makeUtc(year, month, day, hour, minute);
  const offsets = new Set<number>();
  for (let hours = -48; hours <= 48; hours += 6) offsets.add(zoneOffset(desired + hours * 3_600_000, zone));
  const matches = [...offsets]
    .map((offset) => desired - offset)
    .filter((timestamp) => pseudoLocalTimestamp(timestamp, zone) === desired)
    .sort((a, b) => a - b);
  if (matches.length) return matches[0]!;

  for (let timestamp = desired - 48 * 3_600_000; timestamp <= desired + 48 * 3_600_000; timestamp += 15 * 60_000) {
    const before = zoneOffset(timestamp, zone);
    const after = zoneOffset(timestamp + 15 * 60_000, zone);
    if (after <= before) continue;
    const transition = timestamp + 15 * 60_000;
    const missingStart = transition + before;
    const missingEnd = transition + after;
    if (desired >= missingStart && desired < missingEnd) return desired - before;
  }
  throw new DomainValidationError([error('date_out_of_range', 'date')]);
}

export function resolveOccurrence(
  date: string,
  time: AppointmentTime,
  zone: string,
): Occurrence {
  const start = resolveLocalStart(date, time.start, zone);
  const end = resolveLocalStart(date, time.end, zone);
  return {
    date,
    start: time.start,
    end: time.end,
    startUtc: new Date(start).toISOString(),
    endUtc: new Date(end).toISOString(),
  };
}

export function findDeadlineViolations(
  occurrences: Occurrence[],
  deadlineMinutes: number,
  now: string,
): { date: string; startTime: string; endTime: string; deadlineUtc: string }[] {
  if (deadlineMinutes < 0) throw new DomainValidationError([error('deadline_negative', 'cancellationDeadlineMinutes')]);
  const nowMs = Date.parse(now);
  return occurrences
    .map((occurrence) => ({
      date: occurrence.date,
      startTime: occurrence.start,
      endTime: occurrence.end,
      deadlineUtc: new Date(Date.parse(occurrence.startUtc) - deadlineMinutes * 60_000)
        .toISOString()
        .replace('.000Z', 'Z'),
    }))
    .filter((occurrence) => nowMs >= Date.parse(occurrence.deadlineUtc))
    .sort((a, b) => compareDate(a.date, b.date) || a.startTime.localeCompare(b.startTime));
}

export function validateNotPast(
  schedule: ScheduleRule,
  occurrences: Occurrence[],
  zone: string,
  now: string,
): ValidationError[] {
  const errors: ValidationError[] = [];
  const today = localParts(Date.parse(now), zone).slice(0, 3).map((part) => String(part).padStart(2, '0'));
  const todayDate = `${today[0]}-${today[1]}-${today[2]}`;
  if (schedule.periodStart < todayDate) {
    errors.push(error('date_in_past', schedule.type === 'SingleDate' ? 'date' : 'period.start'));
  }
  if (occurrences.some((occurrence) => Date.parse(occurrence.startUtc) <= Date.parse(now))) {
    errors.push(error('time_in_past', 'time.start'));
  }
  return errors;
}

export function timesOverlap(a: AppointmentTime, b: AppointmentTime): boolean {
  return a.start < b.end && b.start < a.end;
}

export function periodsOverlap(a: { start: string; end: string }, b: { start: string; end: string }): boolean {
  return a.start <= b.end && b.start <= a.end;
}

export function findConflicts(
  request: BookingRule,
  existing: BookingRule[],
  now: string,
  excludeId?: number,
): Clash[] {
  const requestErrors = validateRule(request.time, request.schedule);
  if (requestErrors.length) {
    throw new DomainValidationError(requestErrors);
  }
  const requestedDates = generatedDates({ schedule: request.schedule, removedDates: request.removedDates });
  const conflicts: Clash[] = [];
  for (const other of existing) {
    if (
      other.bookId !== request.bookId ||
      other.status !== 'Active' ||
      other.id === excludeId
    ) continue;
    let otherDates = generatedDates({
      schedule: other.schedule,
      removedDates: other.removedDates,
      frozenDates: other.frozen?.map((row) => row.date),
      movedDates: other.movedDates,
    });
    if (other.effectiveFrom && other.timeZoneId) {
      const cutoff = Date.parse(other.effectiveFrom);
      otherDates = otherDates.filter(
        (date) => resolveLocalStart(date, other.time.start, other.timeZoneId!) >= cutoff,
      );
    }
    for (const date of requestedDates) {
      if (!otherDates.includes(date) || !timesOverlap(request.time, other.time)) continue;
      conflicts.push({
        date,
        startTime: other.time.start,
        endTime: other.time.end,
        otherBookingId: other.id,
        otherReferenceNumber: other.referenceNumber,
        otherUserName: other.ownerName,
      });
    }
    for (const frozen of other.frozen ?? []) {
      if (frozen.date <= dateToday(now) || Date.parse(frozen.endUtc) <= Date.parse(now)) continue;
      if (requestedDates.includes(frozen.date) && timesOverlap(request.time, { start: frozen.start, end: frozen.end })) {
        conflicts.push({
          date: frozen.date,
          startTime: frozen.start,
          endTime: frozen.end,
          otherBookingId: other.id,
          otherReferenceNumber: other.referenceNumber,
          otherUserName: other.ownerName,
        });
      }
    }
  }
  return conflicts.sort(
    (a, b) =>
      a.date.localeCompare(b.date) ||
      a.otherReferenceNumber.localeCompare(b.otherReferenceNumber) ||
      a.otherBookingId - b.otherBookingId ||
      a.startTime.localeCompare(b.startTime) ||
      a.endTime.localeCompare(b.endTime),
  );
}

function dateToday(now: string): string {
  return new Date(now).toISOString().slice(0, 10);
}
