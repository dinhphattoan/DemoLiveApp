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

The existing domain suite still contains 162 tests. These six model tests are
database-free; the M8 real-database API harness below complements them.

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

## M8 real PostgreSQL API integration tests

`tests\LibraryBooking.Api.IntegrationTests` uses xUnit, `WebApplicationFactory`,
NodaTime `FakeClock` and Respawn 7 against **real PostgreSQL 17**. It does not use
EF InMemory, SQLite, containers or success-shaped skipped tests.
The fixture requires an admin connection with `CREATE DATABASE` permission:

```powershell
$env:ConnectionStrings__TestAdmin = '<PostgreSQL maintenance/admin connection string>'
try {
    dotnet build LibraryBooking.slnx -c Release
    dotnet test LibraryBooking.slnx -c Release --no-build --no-restore
    # Or just the integration harness, including build:
    dotnet test tests\LibraryBooking.Api.IntegrationTests -c Release
} finally {
    Remove-Item Env:\ConnectionStrings__TestAdmin -ErrorAction SilentlyContinue
}
```

For persistent local configuration outside the repository instead:

```powershell
dotnet user-secrets set 'ConnectionStrings:TestAdmin' '<PostgreSQL maintenance/admin connection string>' --project tests\LibraryBooking.Api.IntegrationTests
dotnet test tests\LibraryBooking.Api.IntegrationTests -c Release
```

Environment variables take precedence over the integration project's optional
user-secrets. No application/default connection is used as a fallback. Missing
configuration, an unavailable server or missing database-creation permissions
**fail** fixture initialization; no tests are skipped.

Each fixture/run creates exactly one database named `lb_test_<random-guid>`,
applies the real migration and uses its generated connection exclusively. The
maintenance database is used only for create/drop, never application data.
Respawn resets the fixture database between tests, preserving
`__EFMigrationsHistory`. Tests in this collection are serialized; concurrency
tests explicitly create independent contexts inside their test. A migration
opt-in test recreates only this owned database's `public` schema.
M9 re-seeds only the two roles after each Respawn reset; startup seeding also runs
against the fixture database. The unavailable-database health test and pre-schema
migration-disabled test remove only the hosted role seeder through **test-only DI**,
so those isolated probes can run; production has no skip-seeding switch.
No shared/application database is migrated, reset, seeded or dropped.

All contexts/connections and in-process HTTP factories are disposed. Fixture
cleanup clears Npgsql pools and drops **only its exact generated database**,
including on initialization failure after creation; it never sweeps a prefix or
stops the local PostgreSQL service. No persistent HTTP helper/server is needed.
After a forcibly terminated test process, an operator may need to remove that
run's known database manually; do not bulk-delete other runs' test databases.

The 36 integration cases cover:

* HTTP 200 `/health` against real PostgreSQL, explicit 503 unhealthy with an
  unreachable endpoint, opt-in and idempotent migrations, no production test
  endpoints, FakeClock/NodaTime JSON, explicit allowed/disallowed CORS origins;
* safe ProblemDetails for lock timeout, deadlock/serialization, unique conflicts,
  EF concurrency and unexpected SQL errors; a real blocked book lock returns
  HTTP 409 and succeeds after rollback; a real `xmin` race is mapped to conflict;
* actual JSONB/timestamptz/date columns and catalog/refund composite primary keys;
  generic CRUD, composite Find, tracked versus no-tracking reads, Read Committed,
  transaction-local timeout, commit/rollback/disposal and context reuse;
* 2,500 reversed/duplicate book IDs locked in ascending 1000/1000/500 batches,
  `SKIP LOCKED`, lock release, stale tracked price/current-rule refresh, shared
  rule readers blocking a version switch, transaction preconditions and dirty-row
  rejection;
* references 1–3 then 4–5, a fresh date restarting at one, repeated dates,
  opposite-date-order concurrent allocations, unique contiguous results, full
  rollback of references/book inserts/other changes, invalid date/count guards and
  sequence exhaustion rolling back earlier-date blocks without integer overflow.

Verified M8 baseline: **204 passed = 162 domain + 6 infrastructure + 36 integration**,
zero skipped; Release solution build has zero warnings/errors. Booking-level
clash/settlement scenarios, web and E2E tests remain later milestones.

## M9 Identity, exclusive roles and antiforgery

The 36 added auth cases use the same real-PostgreSQL factory/fixture, never an
in-memory Identity store. Run the focused suite with:

```powershell
$env:ConnectionStrings__TestAdmin = '<PostgreSQL maintenance/admin connection string>'
try {
    dotnet test tests\LibraryBooking.Api.IntegrationTests -c Release --filter FullyQualifiedName~AuthTests
} finally {
    Remove-Item Env:\ConnectionStrings__TestAdmin -ErrorAction SilentlyContinue
}
```

Coverage includes:

* 201 registration, server-normalized email, exclusive Community membership,
  exactly one USD1000 InitialGrant, injected-clock timestamps, `/me` and
  `ICurrentUser`; malformed, weak, duplicate (including concurrent), future-DOB
  and invalid reference requests leave no partial rows.
* Unknown role/balance/security fields are rejected; real ledger-trigger failure,
  missing role and a test-only Identity validator failure during the membership
  update all roll back user/membership/history/ledger. Triggers/functions are
  removed in `finally`; injected validators never enter the production host.
* Login/logout/me, generic wrong/unknown-password 401, persisted successful and
  nullable-unknown-user failure events; logout rejects copied cookies, not just
  the browser's deleted cookie. History retains only the planned IP/User-Agent
  metadata, never credential payloads or Cookie/Authorization headers.
* Anonymous protected requests yield 401 even on unsafe logout; Community's
  admin probe yields 403, server fixture role reassignment enables Admin and
  removes Community access immediately. All probes exist only in the test
  assembly; production routes are checked separately.
* Concurrent/idempotent role seeding, database rejection of two simultaneous
  roles, startup migration ordering, HttpOnly/Secure/SameSite/nonpersistent
  cookies, explicit local HTTP override and invalid cross-site config failures.
* Missing/mismatched/stale antiforgery tokens reject mutations, including login
  and same-origin requests; refresh after identity changes. Credentialed
  cross-origin token issuance and protected registration work with SameSite=None.
* Both demo-visibility flag values expose no credentials and seed no users in M9.

See `backend.md` for exact cookie/proxy settings and the frontend token protocol.
Full Release verification: **240 passed = 162 domain + 6 infrastructure +
72 integration (36 existing + 36 auth)**, zero skipped. No shared database or
persistent HTTP helper is used.

## M10 reference seed, catalog and profile acceptance

The **59** `CatalogProfileTests` cases extend the same real-PG17 owned-database
fixture. Focused command:

```powershell
# Set ConnectionStrings__TestAdmin through process configuration as above.
dotnet test tests\LibraryBooking.Api.IntegrationTests -c Release --filter FullyQualifiedName~CatalogProfileTests
```

Test factories explicitly override both seed flags and demo visibility to false
by default, so inherited developer demo settings cannot populate earlier tests.
Demo-enabled cases inject randomly generated policy-compliant passwords into
in-memory **test process configuration**, never committed credential literals or
logged settings. No new packages, migrations or shared-database operations are
needed. Coverage includes:

* Startup seed twice with byte-for-byte unchanged persisted rows, timestamps,
  password hashes, memberships, grants, events, rules and joins; concurrent
  reference-only seeds are also idempotent.
* Exact fresh counts: 3 branches with facilities, 4 libraries in the prescribed
  zones, 5 branch-library joins, 10 genres, 40 books and 80 book-genre joins;
  shared titles, varied prices, 4 users with exclusive roles, 4 InitialGrants of
  USD1000 and rule v1 (1440-minute deadline, 50% RefundOnCancellation, 48 hours).
  No bookings, refunds or booking-reference sequences are created.
* Demo/visibility flag matrix, off-by-default no-account/no-catalog behavior,
  per-setting missing-password startup failures before seed writes, weak-password
  rollback, collision with an existing registered account without takeover,
  credential login for both roles and suppression after password/role changes.
  Reference-only mode creates no fake administrator/rule creator.
* Authenticated branch facilities, narrowed library unions with per-zone local
  clock/branch IDs, genre metadata/colors, OR within branch/library/genre groups
  and AND across groups, distinct IDs/totals across both many-to-many joins,
  incompatible known selections, literal case-insensitive text filtering.
* Stable 30+10 paging, totals/hasMore/nextSkip, out-of-range empty pages and an
  additional 190-book test proving `/books/ids` is not bounded by the 100-row page
  maximum. Negative/malformed/overflow paging, unknown/nonpositive/blank filter
  IDs yield existing validation ProblemDetails.
* Profile GET/PUT, favorites deduplication/replacement/clearing, nullable branch,
  fresh-context persistence and timestamp updates; immutable email/identity,
  security stamps/hash, roles, grant and created timestamp remain unchanged.
  Unknown read-only/ownership body fields are rejected.
* Atomic invalid-reference/DOB/name rejection and a real PostgreSQL trigger
  failure rolling back profile/favorite changes; the trigger/function are
  removed in `finally`. Birthday UTC-midnight, leap-day and age-zero boundaries
  are deterministic through a **factory-local** FakeClock; stored and computed
  ages agree on save, and GET computes age without requiring a write.
* Every reference/profile route requires authentication; anonymous PUT returns
  401, missing CSRF returns `csrf_invalid`, role probes retain 403 and both roles
  can edit only their own profile. A query owner ID cannot redirect an update.

Full Release verification after M10: **299 passed = 162 domain + 6 infrastructure
+ 131 integration (all 72 previous + 59 M10)**; zero failed/skipped. Build: zero
warnings/errors. The fixture/factories/contexts are disposed and the exact owned
`lb_test_<guid>` database is dropped at completion; no long-lived server, scratch
files or shared-database changes. See `backend.md` for exact seed settings,
credential guards, route DTOs, repeated query keys and CSRF protocol.

## M11 booking preview and create

The 15 real-PostgreSQL `BookingCreateTests` exercise preview/create, single and
recurring saves, server-owned snapshots and no immediate charge, owner-zone
reference dates, same-title books in different libraries, full conflict-date
reporting, multi-book atomic rejection and duplicate-ID normalization, removed
dates, half-open touching appointments, weekly/monthly recurrence matching,
past/deadline/invalid-schedule errors, both price and rule `terms_changed`
responses, required agreement, Community-only access, advisory Active-rule
visibility, rollback after a post-allocation insert failure, and a 1,000-book
request. They use the fixture's isolated `lb_test_<guid>` database; no shared
database is reset or removed.

Run the focused cases with a local PostgreSQL maintenance connection supplied
only in the current process environment:

```powershell
$env:ConnectionStrings__TestAdmin = '<isolated PostgreSQL maintenance connection string>'
try {
    dotnet test tests\LibraryBooking.Api.IntegrationTests -c Release --filter FullyQualifiedName~BookingCreateTests
} finally {
    Remove-Item Env:\ConnectionStrings__TestAdmin -ErrorAction SilentlyContinue
}
```

M12 concurrency stress cases remain intentionally separate. M11 Release
verification: **314 passed = 162 domain + 6 infrastructure + 146 integration**,
zero skipped; solution build has zero warnings/errors.
