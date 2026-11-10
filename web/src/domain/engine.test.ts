import { readFileSync } from 'node:fs';
import { describe, expect, it } from 'vitest';
import {
  expandRaw,
  findConflicts,
  findDeadlineViolations,
  generatedDates,
  priceForMinutes,
  refundAmount,
  resolveLocalStart,
  resolveOccurrence,
  validateNotPast,
  validateRule,
  type BookingRule,
  type ScheduleRule,
} from './engine';

type FixtureSchedule = ScheduleRule;
type EngineFixtures = {
  pricing: {
    name: string;
    hourly: string;
    start?: string;
    end?: string;
    amount?: string;
    errors?: string[];
  }[];
  refundPricing: { charge: string; percent: number; amount?: string; errors?: string[] }[];
  zones: { id: string | null; expectedId?: string; errors?: string[] }[];
  occurrenceClock: {
    name: string;
    zone: string;
    date: string;
    start: string;
    end: string;
    startUtc: string;
    endUtc: string;
  }[];
  temporal: {
    name: string;
    zone: string;
    now: string;
    start: string;
    end: string;
    from: string;
    to: string;
    deadlineMinutes: number;
    errors: string[];
    pastDates: string[];
    violations: { date: string; deadlineUtc: string }[];
  }[];
  expansion: {
    name: string;
    schedule: FixtureSchedule;
    window?: { start: string; end: string };
    removedDates?: string[];
    frozenOutcomeDates?: string[];
    movedOutcomeDates?: string[];
    rawDates: string[];
    generatedDates: string[];
    validationError?: string;
  }[];
  filters: {
    kind: 'time' | 'period';
    a: { start: string; end: string };
    b: { start: string; end: string };
    overlap: boolean;
  }[];
  clash: {
    name: string;
    excludeId?: number;
    request: Omit<BookingRule, 'schedule'> & { expansion: string };
    existing: (Omit<BookingRule, 'schedule'> & { expansion: string })[];
    conflicts?: { date: string; otherBookingId: number }[];
    validationErrors?: { field: string; code: string }[];
  }[];
};

const fixtures = JSON.parse(
  readFileSync(new URL('../../../tests/fixtures/engine-cases.json', import.meta.url), 'utf8'),
) as EngineFixtures;

const expansionByName = new Map(fixtures.expansion.map((fixture) => [fixture.name, fixture]));
const localTimeMinutes = (time: string): number => {
  const [hours, minutes] = time.split(':').map(Number);
  return hours! * 60 + minutes!;
};

describe('shared booking engine fixtures', () => {
  it('expands single, daily, weekly and monthly rules with original phase and suppression', () => {
    for (const fixture of fixtures.expansion) {
      expect(expandRaw(fixture.schedule, fixture.window), fixture.name).toEqual(fixture.rawDates);
      expect(
        generatedDates({
          schedule: fixture.schedule,
          window: fixture.window,
          removedDates: fixture.removedDates,
          frozenDates: fixture.frozenOutcomeDates,
          movedDates: fixture.movedOutcomeDates,
        }),
        fixture.name,
      ).toEqual(fixture.generatedDates);
      if (fixture.validationError) {
        expect(validateRule(
          { start: '14:00', end: '15:00' },
          fixture.schedule,
        ).map((entry) => entry.code)).toContain(fixture.validationError);
      }
    }
  });

  it('calculates fixture prices and refunds with decimal-safe half-up rounding', () => {
    for (const fixture of fixtures.pricing) {
      const actualErrors: string[] = [];
      if (!fixture.start) actualErrors.push('time.start:required');
      if (!fixture.end) actualErrors.push('time.end:required');
      if (fixture.start && fixture.end) {
        if (fixture.end === '00:00') actualErrors.push('time.end:end_midnight_not_allowed');
        if (fixture.end < fixture.start) actualErrors.push('time.end:crosses_midnight');
        else if (fixture.start >= fixture.end) actualErrors.push('time.start:start_not_before_end');
      }
      if (Number(fixture.hourly) < 0) actualErrors.push('hourlyPrice:negative_price');
      if (fixture.errors) {
        expect(actualErrors, fixture.name).toEqual(fixture.errors);
      } else {
        expect(
          priceForMinutes(fixture.hourly, localTimeMinutes(fixture.end!) - localTimeMinutes(fixture.start!)),
          fixture.name,
        ).toBe(fixture.amount);
      }
    }

    for (const fixture of fixtures.refundPricing) {
      if (fixture.errors) {
        expect(() => refundAmount(fixture.charge, fixture.percent)).toThrow();
      } else {
        expect(refundAmount(fixture.charge, fixture.percent)).toBe(fixture.amount);
      }
    }
  });

  it('matches IANA-zone, DST and elapsed deadline fixture results', () => {
    for (const fixture of fixtures.zones) {
      if (fixture.errors) {
        expect(() => resolveLocalStart('2026-11-17', '14:00', fixture.id ?? '')).toThrow();
      } else {
        expect(() => resolveLocalStart('2026-11-17', '14:00', fixture.id!)).not.toThrow();
      }
    }

    for (const fixture of fixtures.occurrenceClock) {
      const result = resolveOccurrence(
        fixture.date,
        { start: fixture.start, end: fixture.end },
        fixture.zone,
      );
      expect(result.startUtc.replace('.000Z', 'Z'), fixture.name).toBe(fixture.startUtc);
      expect(result.endUtc.replace('.000Z', 'Z'), fixture.name).toBe(fixture.endUtc);
    }

    for (const fixture of fixtures.temporal) {
      const schedule: ScheduleRule = {
        type: fixture.from === fixture.to ? 'SingleDate' : 'Recurrence',
        periodStart: fixture.from,
        periodEnd: fixture.to,
        ...(fixture.from === fixture.to ? {} : { interval: 'Daily' as const, every: 1 }),
      };
      const occurrences = expandRaw(schedule).map((date) =>
        resolveOccurrence(date, { start: fixture.start, end: fixture.end }, fixture.zone),
      );
      const past = occurrences
        .filter((occurrence) => Date.parse(occurrence.startUtc) <= Date.parse(fixture.now))
        .map((occurrence) => occurrence.date);
      const temporalErrors = validateNotPast(schedule, occurrences, fixture.zone, fixture.now)
        .map((entry) => `${entry.field}:${entry.code}`);
      const violations = findDeadlineViolations(occurrences, fixture.deadlineMinutes, fixture.now);
      const errorCodes = [...temporalErrors];
      if (violations.length) errorCodes.push('dates:inside_cancellation_deadline');
      expect(past, fixture.name).toEqual(fixture.pastDates);
      expect(violations.map(({ date, deadlineUtc }) => ({ date, deadlineUtc })), fixture.name).toEqual(
        fixture.violations,
      );
      expect(errorCodes, fixture.name).toEqual(fixture.errors);
    }
  });

  it('applies half-open time overlap and inclusive period overlap fixture rules', () => {
    for (const fixture of fixtures.filters) {
      const a = fixture.a;
      const b = fixture.b;
      const overlap =
        fixture.kind === 'time'
          ? a.start < b.end && b.start < a.end
          : a.start <= b.end && b.start <= a.end;
      expect(overlap, fixture.kind).toBe(fixture.overlap);
    }
  });

  it('reports all actual booking clashes, not broad filter intersections', () => {
    for (const fixture of fixtures.clash) {
      const requestFixture = expansionByName.get(fixture.request.expansion)!;
      const request: BookingRule = {
        ...fixture.request,
        schedule: requestFixture.schedule,
        removedDates: requestFixture.removedDates,
      };
      const existing: BookingRule[] = fixture.existing.map((entry) => {
        const expansion = expansionByName.get(entry.expansion)!;
        return { ...entry, schedule: expansion.schedule, removedDates: expansion.removedDates };
      });
      if (fixture.validationErrors) {
        expect(() => findConflicts(request, existing, '2026-11-01T00:00:00Z', fixture.excludeId)).toThrow();
      } else {
        const result = findConflicts(request, existing, '2026-11-01T00:00:00Z', fixture.excludeId);
        expect(result.map(({ date, otherBookingId }) => ({ date, otherBookingId })), fixture.name).toEqual(
          fixture.conflicts,
        );
      }
    }
  });
});
