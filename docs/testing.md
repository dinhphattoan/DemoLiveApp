# Testing

The domain project has pure xUnit tests for result values, persistence-facing
contracts, scheduling validation, rule expansion, overlap filters and clashes.
The expansion and clash tests read
`tests\fixtures\engine-cases.json`, a shared fixture format intended for the
later Vitest domain port. Run them from the repository root:

```powershell
dotnet test tests\LibraryBooking.Domain.Tests -c Release
```

Clash coverage includes disjoint recurrence dates despite passing filters,
Tuesday versus monthly day 17, removals, touching appointments, book/status/self
exclusions, all dates across multiple opposing bookings, deterministic ordering,
inclusive boundaries, daily/weekly/monthly clipping without phase changes,
frozen stored times outside edited rules, moved dates, effective cutoffs,
visibility-safe nullable names, and structured malformed-request failures.
The rule-based and pre-expanded request contracts are checked for parity.

Build all projects in the solution with:

```powershell
dotnet build LibraryBooking.slnx -c Release
```

The repository's later integration, web, and end-to-end test suites are added
by their respective milestones.
