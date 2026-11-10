# Domain

`src\LibraryBooking.Domain` targets .NET 10 and is framework-free; NodaTime is
its only runtime package dependency. Domain contracts use immutable records and
NodaTime date/time values so persistence and API layers can map them without
introducing EF Core types into the domain.

The current domain milestone provides:

- Lifecycle, schedule, refund, cancellation, occurrence, and ledger enums.
- Rule-set and booking-terms snapshots, plus occurrence settlement and split
  metadata (`ReturnedAt` records automatic return at the appointment end;
  `Frozen` retains a started occurrence; `MovedToBookingId` and `MovedAt`
  represent the original booking's split stub).
- Scheduling records including `AppointmentTime`, `ScheduleRule`, and
  `BookingState.SplitFromBookingId`.
- `Result<T>` and field-keyed `ValidationError` values.
- `RuleValidator.Validate`, which aggregates structural schedule and time
  errors and rejects a rule whose raw expansion contains no dates. Removed
  dates and outcome suppression do not affect that check.
- `Expander.ExpandRaw`, `Generated`, and `Occurrences`. Expansion is inclusive,
  uses the booking owner's calendar dates, and accepts an optional `DateInterval`
  window without changing the recurrence phase. Daily rules anchor to the
  period start, weekly rules anchor to the Monday–Sunday week containing it,
  and monthly rules skip months that do not contain the requested day.
  Generated dates exclude removed, frozen, moved, and pre-`EffectiveFrom`
  occurrences; frozen outcomes are retained by `Occurrences` with their stored
  times.
- `Filters.TimeOverlap` uses half-open appointments (touching endpoints are
  allowed); `PeriodOverlap` uses inclusive date intervals. These are prefilters,
  never proof of a clash.
- `ClashChecker.FindConflicts` returns a `Result<IReadOnlyList<Conflict>>`,
  accepting either the existing `ClashRequest` date-set contract or a proposed
  `BookingState`. The rule-based overload validates before expansion and uses
  the same `Expander` as existing bookings, including removals, frozen/moved
  suppression and the effective cutoff. A fully suppressed valid rule is allowed.
  Both rules are expanded only in their intersecting coverage window without
  re-anchoring (frozen dates extend coverage beyond an edited rule).
  Only Active rows with the same book ID participate; pass `excludeId` on edits.
  Every matching date from every opposing row is returned, sorted by date,
  ordinal reference number, booking ID and time (not only the first date).
  Conflict times belong to the opposing occurrence.
  Pass `now` explicitly for frozen-outcome checks: frozen occurrences retain their
  own date/time even outside the current rule, and stop blocking at `EndUtc`.
  Moved stubs never block. No system clock or temporal/deadline validation is used.
  `OwnerName` must already be visibility-safe when mapped into `BookingState`;
  the checker preserves that nullable display value without looking up identities.
  Malformed requests and relevant expansion failures produce structured errors,
  not successful empty conflict lists.
- `PriceCalculator.OccurrencePrice` uses decimal booked **wall-clock minutes**
  (`hourly * minutes / 60`), rounding USD cents half-up. It does not charge for
  elapsed UTC duration: New York 2027-03-14 02:30–04:00 costs 90 minutes even
  though the resolved instants are 30 minutes apart. On the autumn overlap,
  01:30–02:30 costs 60 minutes although 120 minutes elapse.
  `RefundAmount` uses the same decimal half-up rounding, without planning refunds.
  Missing/invalid appointments, negative amounts, invalid percentages and
  decimal overflow produce structured errors.
- `OccurrenceClock.ResolveZone` accepts only explicit TZDB/IANA IDs, never
  Windows IDs or a machine/viewer-zone fallback. Callers persist the selected
  library zone ID on creation and resolve that **snapshot** on later operations,
  not the library's current zone. `Start`/`End` and `Resolve` share NodaTime's
  `LenientResolver`: shift gaps forward by the gap duration, choose the earlier
  occurrence in overlaps. Start and end are independently resolved; wall-clock
  appointment validation remains unchanged. `Expander` uses these same helpers,
  including its `EffectiveFrom` cutoff.
- `DeadlineCalculator.Deadline` subtracts elapsed minutes from the start instant,
  not calendar hours. Minutes must be nonnegative; out-of-range deadlines fail
  explicitly. `OwnerCalendar.Today` uses only `now.InZone(ownerZone).Date`.
- `TemporalValidator.ValidateNotPast` preserves structural/empty-expansion errors,
  then reports owner-calendar past dates (`date` for singles, `period.start` for
  recurrence) and starts at or before now (`time.start`, with every past date
  in `Meta["dates"]`). `ValidateCreate` additionally checks every expanded date
  against the supplied current deadline. `FindInsideDeadline` returns all
  violations sorted by date/time, including equality (`now >= deadline`).
  `ValidateCreate`/`ValidateNewlyReserved` expose them as
  `inside_cancellation_deadline`, field `dates`, with the complete typed
  `IReadOnlyList<DeadlineViolation>` in `Meta["dates"]`: book ID, date,
  start/end time and deadline instant, ready for API/modal mapping.
  No charging or state mutation occurs.
- `ValidateNewlyReserved` takes an explicitly selected list of resolved
  occurrences and the booking's **snapshotted** deadline, not the current rule
  set. M6 must select changed/new (date,time) pairs and exclude unchanged,
  frozen and split/moved charged dates before calling it; this helper does not
  infer splits or reject already charged unchanged dates. An empty list passes
  temporal validation (M6 separately decides whether an edit has any candidates).
  M6 also applies parameter/past-period validation to the proposed rule.
- `ReferenceNumberFormat.Format` produces `BKyyyyMMddxxxxx` (15 invariant
  characters), using the explicit owner date or `now` plus the snapshotted
  owner zone. The daily counter starts at 1 (`00001`), ends at 99999 and fails
  with `sequence_exhausted` above it. Nonpositive counters and dates outside
  ISO years 0001–9999 fail explicitly. This is formatting only: no allocation,
  persistence or counter increment is performed.

Build the domain and solution from the repository root:

```powershell
dotnet build LibraryBooking.slnx -c Release
```

`tests\fixtures\engine-cases.json` contains shared expansion, filter and clash
cases consumed by xUnit and intended for the later TypeScript port. Filter rows
contain `kind`, `a`, `b`, and expected `overlap`. Clash rows contain `request`,
`existing`, optional `excludeId`, and ordered `conflicts` (`date`,
`otherBookingId`), or expected field/code `validationErrors`. Booking inputs
reference a named `expansion` row (including its removed dates) and supply ID,
book ID, reference number, nullable safe owner name, status, and time.
All dates/times are ISO strings, enums use their names,
and shared clash cases use UTC with `now = 2026-11-01T00:00:00Z`.

M5 adds `pricing`, `refundPricing`, `zones`, `occurrenceClock`, `temporal`, and
`references` sections, all consumed by xUnit. Money is encoded as decimal strings
(not binary JSON floating-point); times are `HH:mm`, instants UTC ISO strings.
Expected `errors` are `field:code` strings. Clock cases include expected
start/end/deadline instants, elapsed minutes and wall-clock price. Temporal cases
use `from`/`to` as a single date when equal, otherwise daily recurrence;
`pastDates` and `violations[{date,deadlineUtc}]` are complete expected lists.
References include the expected owner date and padded number or counter error.
These machine-readable expectations are intended for the later TypeScript port.
