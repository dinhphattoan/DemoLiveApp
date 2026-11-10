# Testing

## Browser smoke suite

The Playwright Chromium smoke suite exercises the real UI, API and a disposable
PostgreSQL database, including create/clash, edit/cancel, charged-date splits,
automatic settlement, refunds and admin price snapshots. See
[the E2E guide](../e2e/README.md) for environment variables and cleanup behavior.

```powershell
npm --prefix e2e ci
npm --prefix e2e run install-browser
# Set ConnectionStrings__TestAdmin in this process only.
npm --prefix e2e run typecheck
npm --prefix e2e test
```

Final delivery uses focused backend tests, frontend build/unit checks and this
single-browser smoke suite rather than repeated full-suite stress runs.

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

## M12 deterministic create concurrency

`tests\LibraryBooking.Api.IntegrationTests\Concurrency\CreateConcurrencyTests`
adds seven real-PostgreSQL cases. Requests go through the actual
`POST /api/bookings` endpoint, with separate authenticated Community users,
cookie containers and refreshed antiforgery tokens. No production service,
repository, exception or transaction is replaced.

* Same book/date with overlapping appointments: one request owns the book's
  `FOR UPDATE` lock while the other waits on that backend. Only after the
  wait is observed is the winner released. Exactly one HTTP 201 and one HTTP
  409 `clash` result; `saved:false`, conflict date and winner reference are
  checked. The loser must re-read the newly committed booking, not a stale
  pre-lock view. Exactly one booking and one reference number survive.
* An independent external transaction holds the real book row. With a
  factory-local 2,000 ms lock timeout, the blocked create returns HTTP 409
  `lock_timeout`, leaving bookings and reference sequences empty. Rolling
  back the holder and retrying saves reference number one.
* Two multi-book requests submit `[2,1]` and `[1,2]`. A factory-local lock batch
  size of one forces separate production lock commands. Both independent
  request contexts/connections must issue `[1]`, then `[2]`, with
  `ORDER BY id FOR UPDATE` and without `SKIP LOCKED`. The second request is
  observed blocked on the first book before release. Touching, nonclashing
  appointments both return 201 (four bookings); overlapping appointments
  return 201/409 (two bookings, no partial losing save). Owner/book/time
  consistency and distinct contiguous references are checked.
* Different books in Asia/Ho_Chi_Minh and Europe/London have the same owner-zone
  creation date. The first request pauses after allocating its reference but
  before inserting; the second genuinely waits on the production sequence
  upsert. Both return 201 with distinct contiguous references and the correct
  saved time zones.
* The real creator's rule-set `FOR SHARE` blocks an independent SQL transaction
  that switches the current version. After release both commit, the booking
  retains version one's deadline, and version two is current. **Admin PUT HTTP
  coverage is deferred to M17**, when that endpoint exists; M12 does not
  introduce a future admin endpoint.
* An external reverse-order book locker deliberately forms a real two-backend
  lock cycle with an HTTP create. Both blocking directions are observed.
  PostgreSQL detects the deadlock, the create maps it to HTTP 409 `deadlock`,
  all its rows/counters roll back, and retry after external rollback succeeds.
  Only the external transaction's `deadlock_timeout` is raised to 10 seconds
  so the API's normal detector acts first; no SQLSTATE is injected.

### Coordination, isolation and cleanup

A **test-only EF command interceptor** records PostgreSQL backend PIDs,
DbContext IDs, SQL and lock batches. Async completion signals pause the first
request only after the actual book/rule lock command completes, or before the
booking insert when the transactional reference allocation already exists.
Independent observer connections poll `pg_stat_activity` and
`pg_blocking_pids`, requiring a live `Lock` wait on the expected blocker and SQL
in the fixture's database. This is server-state polling, not a startup sleep:
sequential execution, a missing transaction, a missing lock, or reversed
acquisition order cannot satisfy the assertions. Successful test output includes
the owned database, wait edges, backend PIDs and per-context lock order.

All signals, requests and polling have 20-second cancellation/deadline bounds.
`finally` releases gates, cancels and drains pending requests/commands;
transactions, readers, connections, clients and child HTTP factories are
disposed. All final database checks use separate contexts and verify no create
charges/refunds or unexpected reference consumption. The fixture resets/drops
only its exact `lb_test_<guid>` database; pool cleanup now targets only that
fixture connection string, never every Npgsql pool in the shared process.
No helper server or production test hook is added.

Run the new cases repeatedly, then the Release build and complete solution:

```powershell
$env:ConnectionStrings__TestAdmin = '<PostgreSQL maintenance/admin connection string>'
try {
    1..3 | ForEach-Object {
        dotnet test tests\LibraryBooking.Api.IntegrationTests -c Release --filter FullyQualifiedName~CreateConcurrencyTests
        if ($LASTEXITCODE) { throw 'Concurrency repeat failed.' }
    }
    dotnet build LibraryBooking.slnx -c Release
    dotnet test LibraryBooking.slnx -c Release --no-build --no-restore
} finally {
    Remove-Item Env:\ConnectionStrings__TestAdmin -ErrorAction SilentlyContinue
}
```

M12 Release verification: **321 passed = 162 domain + 6 infrastructure +
153 integration (all 314 prior + 7 new)**, zero failed/skipped. The seven new
cases pass in three consecutive targeted runs with observed server-side
blocking; Release build has zero warnings/errors. Each completed run's exact
owned database and its sessions are absent afterward. No production concurrency
bug was exposed or production code changed; M13 remains unimplemented.

## M13 roster, detail and current-owner history

`BookingQueryTests` adds **61 real-PG integration cases** through the production
controllers/services and the existing owned-database fixture. No new packages,
fake database, production test switches, settlement service or edit endpoints
are introduced. M13 supersedes the earlier "unimplemented" milestone note above.

Coverage includes:

* Exact roster section/book/entry shapes, all eligible libraries including empty
  sections, books without bookings, multiple occurrences within a book row,
  distinct same-title books, page size 30 per library, totalBooks/hasMore,
  deterministic See more, and skips beyond total.
* OR within branch/library/genre selections, AND between groups, default branch
  libraries, incompatible selections, deduplicated M2M matches, literal
  case-insensitive reference prefixes, reference AND genre/library/date behavior,
  and empty sections after filtering.
* Current-owner versus other-owner/Admin views; allowed names, no emails, no
  financial/outcome properties for non-owners, omitted charged flags,
  owner-only snapshot terms, and Admin read-only even on an owned historical row.
  Login helpers deliberately remove the CSRF header before every query.
* Removed dates, whole cancellation with a held in-progress occurrence,
  historical Returned chips versus nonoccupying rules, current-owner history
  retention, and automatic occurrence status at start/end equality and immediately
  before/after. Re-reads prove GETs leave status/outcomes/xmin/ledger/refunds intact.
* Weekly anchored two-week phases, inclusive 31-date windows, monthly day 31 and
  missing months; frozen old times both on the edited rule's date and outside
  its new period; effective cutoffs; real moved/split rows with one original
  charge and safe bidirectional detail/history links; fixed split noneditability.
* Snapshotted owner IANA zones despite later library rename/zone changes and a
  viewer-zone header; independent default owner calendars across the date line;
  original snapshot metadata and UTC/deadline values.
* Whole-row detail (not an occurrence query), at most ten next occurrences,
  sorted removals, stable owner-only history pages/status filters, tied creation
  timestamps resolved by ID, no duplicated IDs across pages, empty history,
  nonexistent details, and supplied owner/user IDs unable to alter the owner scope.
* Structured 400 for malformed/overflowing numeric bindings, unknown/nonpositive
  filter IDs, invalid/partial/inverted/too-long dates, paging, overlong references
  and unsupported statuses (including Completed); 401 on all anonymous read routes.

Test-only historical/frozen/split fixtures persist actual FK-linked charge ledger
entries and matching Domain outcomes; moved charges retain their original
booking ID. These seeds do not expose a production bypass for edits or settlement.
Finished historical rows use actual returned outcomes. M13's boundary tests
deliberately leave unsettled Active rows to prove reads were read-only at that
milestone; M14/M15 tests now cover the synchronous and read-time writes.
Upcoming/InProgress/Returned chips derive from the injected clock.

## M14 booking mutations and settlement

`BookingMutationTests` uses isolated PostgreSQL databases and the Testing
adjustable clock to exercise the real command routes. It verifies stable booking ID
and reference on a same-day time edit, owner-only mutation, deadline settlement
before late cancellation, exactly one negative charge ledger entry, the charged
outcome's ledger reference, and a snapshot-policy refund. See `docs/backend.md`
for the exact route payloads and `EditResultDto`.

```powershell
$env:ConnectionStrings__TestAdmin = '<PostgreSQL maintenance/admin connection string>'
dotnet test tests\LibraryBooking.Api.IntegrationTests -c Release --filter FullyQualifiedName~BookingMutationTests
dotnet build src\LibraryBooking.Api\LibraryBooking.Api.csproj -c Release
```

The fixture creates and drops only its generated `lb_test_<guid>` database.
Never point `ConnectionStrings__TestAdmin` at a shared/non-test database.

## M15 settlement background and read catch-up

`SettlementReadTests` advances the Testing-only clock through the antiforgery-
protected endpoint and verifies detail/history reads persist one charge,
automatic return at end, and terminal status without a duplicate ledger row.
`HostTests` starts Production and verifies `/api/testing/clock` returns 404.
The read tests use no `SKIP LOCKED`; concurrent background behavior and
idempotency under races are covered by M16.

```powershell
$env:ConnectionStrings__TestAdmin = '<PostgreSQL maintenance/admin connection string>'
dotnet test tests\LibraryBooking.Api.IntegrationTests -c Release --filter 'FullyQualifiedName~SettlementReadTests|FullyQualifiedName~HostTests'
dotnet build src\LibraryBooking.Api\LibraryBooking.Api.csproj -c Release
```

## M16 settlement concurrency

`Concurrency/SettlementConcurrencyTests` performs one deterministic PostgreSQL
lock race per scenario (no stress loop): a read-catch-up settlement holds the
book lock while a late cancel waits; a cancellation blocked by an external
book lock maps timeout to 409 and succeeds on retry; the hosted background
worker runs alongside a read catch-up; and a time edit waits for deadline
settlement before splitting the charged occurrence. Assertions cover one
charge, the Late outcome/refund key, and the charged outcome on the split row.
The fixture resets its shared adjustable clock before each test so lifecycle
tests cannot leave later create tests inside a cancellation deadline. Book-lock
probes observe the repository's sorted `FROM books WHERE id = ANY` statements;
only booking-row locks require the explicit `xmin` row-version projection.

```powershell
$env:ConnectionStrings__TestAdmin = '<PostgreSQL maintenance/admin connection string>'
dotnet test tests\LibraryBooking.Api.IntegrationTests -c Release --filter FullyQualifiedName~SettlementConcurrencyTests
```

## M17 balance and administrator APIs

`AdminBalanceTests` uses isolated PostgreSQL databases to verify self-scoped
balance/refund reads, positive charge presentation, finance totals that exclude
initial grants, transaction paging/filtering, rules version snapshots, pricing
snapshot preservation, account search, exclusive-role reassignment, session
revocation, last-admin protection, and the HTTP rules PUT waiting behind a
booking creator's real PostgreSQL `FOR SHARE` lock.

```powershell
$env:ConnectionStrings__TestAdmin = '<PostgreSQL maintenance/admin connection string>'
dotnet test tests\LibraryBooking.Api.IntegrationTests -c Release --filter FullyQualifiedName~AdminBalanceTests
dotnet build src\LibraryBooking.Api\LibraryBooking.Api.csproj -c Release
```

## M18 deterministic demo booking seed

`DemoBookingSeedTests` verifies the explicit `Seed:Bookings` opt-in, the
settled lifecycle (including one completed and one in-progress refund, N2 split,
and automatic return), ledger/outcome and reference-sequence invariants,
clash-free active schedules, and idempotent reruns. This uses only the fixture's
generated `lb_test_<guid>` database.

```powershell
$env:ConnectionStrings__TestAdmin = '<PostgreSQL maintenance/admin connection string>'
dotnet test tests\LibraryBooking.Api.IntegrationTests -c Release --filter FullyQualifiedName~DemoBookingSeedTests
```

M18 local demo startup requires `Seed__Reference=true`, `Seed__Demo=true`, and
`Seed__Bookings=true`, plus all four runtime `Demo__Passwords__{admin,alice,bob,carol}`
values. The booking flag is independent and defaults to false. Never commit or
log these passwords.

The Testing clock is `GET/POST /api/testing/clock`, Testing environment only.
GET returns `{now:Instant}`. POST accepts exactly one of `{now:Instant}` or
`{advance:Duration}` (ISO-8601, e.g. `PT2H`, or numeric seconds) and requires
`X-CSRF-TOKEN`. Production returns 404; the M18 seed's local clock never mutates
the application or Testing clock.

Run the focused checks or the complete Release gate:

```powershell
$env:ConnectionStrings__TestAdmin = '<PostgreSQL maintenance/admin connection string>'
try {
    dotnet test tests\LibraryBooking.Api.IntegrationTests -c Release --filter FullyQualifiedName~BookingQueryTests
    dotnet build LibraryBooking.slnx -c Release
    dotnet test LibraryBooking.slnx -c Release --no-build --no-restore
} finally {
    Remove-Item Env:\ConnectionStrings__TestAdmin -ErrorAction SilentlyContinue
}
```

M13 Release verification: **382 passed = 162 domain + 6 infrastructure +
214 integration (all 321 prior + 61 new overall)**, zero failed/skipped. Release
build has zero warnings/errors. The unchanged fixture disposes contexts/factories
and clears only its owned pool before dropping its exact generated
`lb_test_<guid>` database; a read-only PostgreSQL catalog/session check after the
full run found zero remaining test databases/sessions. No shared database was
reset/deleted, credentials persisted, helper server left running, or README edited.
