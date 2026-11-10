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
  errors. It rejects missing appointment times, overnight or midnight-ending
  appointments, inverted periods, invalid recurrence parameters and
  discriminators, invalid weekly weekdays, and monthly day values outside
  1–31. Temporal checks and empty-expansion checks are intentionally handled
  by later milestones.

Build the domain and solution from the repository root:

```powershell
dotnet build LibraryBooking.slnx -c Release
```
