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

M5 adds fixture-driven decimal pricing/refund rounding (including half cents,
one-minute proration, zero and invalid inputs), explicit IANA zone lookup,
same-wall-clock/different-zone instants, exact DST gap/overlap resolution of
both endpoints, elapsed 24-hour deadlines across both DST transitions,
owner-calendar dates, complete temporal violation lists and reference formatting.
Fixtures encode money as decimal strings for a later integer-money TypeScript
port; none use machine/viewer local time.

Additional boundary tests cover nanosecond-before/at/after start and deadline,
snapshotted zones and terms despite later library/rule changes, new reservations
versus unchanged charged dates (selection/splitting remains M6), structural and
empty-expansion error preservation, missing inputs, deadline underflow/negative
values, decimal overflow, invariant reference formatting, sequence limits and
the shared clock's expansion/effective-cutoff behavior around DST.

M6 policy tests cover future-only time/schedule edits and single/recurrence
switches, same-day frozen outcomes, retained/cleared removals, all-date clash
reporting and rollback on rejection. Split handoff tests verify charged outcome
and snapshot retention, moved-date suppression, real-ID materialization guards,
fixed split rows, and late cancellation without a second charge. Cancellation
and settlement tests cover deadline equality, free versus late cancellation,
half-up and zero refunds, elapsed refund completion, operation-key
idempotency, exact automatic-return boundaries, whole-cancel precedence,
fully-removed rules, finished series and DST resolution. These are pure planner
tests; transaction isolation, ID/reference allocation, ledger linking and
concurrent idempotency enforcement belong to later backend milestones.

Build all projects in the solution with:

```powershell
dotnet build LibraryBooking.slnx -c Release
```

## M7 persistence checks

`tests\LibraryBooking.Infrastructure.Tests` adds six focused, database-free tests
for model metadata, historical FK deletion safety, composite keys, JSON deep
snapshots/canonical dates, exact Domain charged/moved-outcome serialization,
scalar NodaTime/money mappings, native xmin and save-time age/immutability guards:

```powershell
dotnet test tests\LibraryBooking.Infrastructure.Tests -c Release
```

The existing domain suite still contains 162 tests. These model tests are not the
M8 API integration harness: no API, database fixture, Respawn or repository is added.

For migration validation, follow the configuration commands in `backend.md`,
pointing `ConnectionStrings__Default` at a **fresh disposable database** named
`m7_validation_<guid>`, never the application/shared database. Generate the SQL,
apply `dotnet ef database update`, and run `has-pending-model-changes`. Inspect
`information_schema.columns` and PostgreSQL's `pg_constraint`/`pg_indexes` for:

* JSONB facilities/removed dates/outcomes, timestamptz instants, date/time columns,
  `numeric(12,2)` money and required unique booking references;
* the catalog joins' and refunds' composite primary keys;
* the three-status CHECK, SingleDate split CHECK, restrictive split/history FKs,
  partial current-rule/ledger uniqueness and native `xmin`;
* EF roundtrips after in-place JSON list changes and real-ID split/stub handoff,
  with charge ledger identity retained on the original; concurrent xmin rejection.

M7 was additionally verified with a one-off direct EF/PostgreSQL probe against an
isolated PG17 database, including those roundtrips, constraints and deletion
protection. The probe database and scratch files were removed after validation.
Use process-only credentials, dispose all contexts/connections, clear pools, and
drop only the exact disposable database created for the check.

The later API integration, web, and end-to-end test suites are added by their
respective milestones.
