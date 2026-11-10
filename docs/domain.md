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
