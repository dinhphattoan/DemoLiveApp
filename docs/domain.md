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

Build the domain and solution from the repository root:

```powershell
dotnet build LibraryBooking.slnx -c Release
```

`tests\fixtures\engine-cases.json` contains the shared rule-expansion cases;
the xUnit domain suite consumes these fixtures.
