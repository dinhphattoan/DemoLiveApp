# Backend

## Persistence (M7)

`src\LibraryBooking.Infrastructure` references Domain and contains the EF Core 10 /
Npgsql model, extended Guid-keyed ASP.NET Core Identity user, and the CLI-generated
`Initial` migration. M8 adds the controller-based `LibraryBooking.Api` host and
repositories. M9 adds Identity authentication, exclusive roles and registration
grants. Catalog/demo seed data, profiles, booking commands and settlement remain
later milestones; there are no booking or manual-return endpoints.

### Configuration and migrations

Use PostgreSQL 17. From the repository root, restore the pinned CLI tool if needed:

```powershell
dotnet tool restore
```

`Persistence\AppDbContextFactory` reads `ConnectionStrings:Default` from
Infrastructure's user-secrets, then environment variables (environment wins).
It deliberately fails with a clear error if neither provides a connection.
It does not load an appsettings file, guess a database, or contain credentials.
Set a connection string locally, using your own isolated database and credentials:

```powershell
$env:ConnectionStrings__Default = '<your PostgreSQL connection string>'
# Alternatively:
dotnet user-secrets set 'ConnectionStrings:Default' '<your PostgreSQL connection string>' --project src\LibraryBooking.Infrastructure

dotnet ef migrations script --project src\LibraryBooking.Infrastructure --configuration Release
dotnet ef database update --project src\LibraryBooking.Infrastructure --configuration Release
dotnet ef migrations has-pending-model-changes --project src\LibraryBooking.Infrastructure --configuration Release
Remove-Item Env:\ConnectionStrings__Default -ErrorAction SilentlyContinue
```

Never put credentials in checked-in configuration or SQL. Runtime DI uses
use `AppDbContext.Configure(options, connectionString)` so NodaTime, snake_case,
the PostgreSQL 17 target and the 1,000-statement batch limit match design time.
`IClock` is optional in the context constructor; absent a supplied clock it uses
`SystemClock.Instance`. User age is read-only and recomputed in completed UTC years
when that user's profile is inserted/updated; it is not a continuously updated age.
Library and booking zone IDs are validated against TZDB on EF saves.

### Schema and history

* All application/Identity tables and columns use snake_case. Explicit
  `branch_libraries`, `book_genres`, and `user_favorite_genres` entities have
  composite primary keys. Identity retains its standard composite keys; a unique
  user-role index enforces at most one role per user. M9 assigns Community on
  registration; administrative role reassignment/last-admin guards remain M17.
* `Instant` maps to `timestamptz`, `LocalDate` to `date`, and `LocalTime` to `time`.
  Identity's inherited `LockoutEnd` remains `DateTimeOffset`/`timestamptz`.
  PostgreSQL temporal columns have microsecond precision; JSON uses NodaTime ISO
  converters. Monetary columns use `numeric(12,2)`; currency is `char(3)`, default USD.
* Facilities, removed dates and outcomes are required JSONB arrays. Converters use
  camelCase, NodaTime ISO values and string enums (no numeric enum values).
  Removed dates are stored distinct and sorted. Deep value-comparer snapshots
  detect in-place list changes and outcome-record replacements. These converted
  properties are whole-document values, not EF-owned JSON aggregates; use
  parameterized PostgreSQL JSON queries when server-side JSON querying is needed.
* Booking references are required `varchar(20)` with a unique index. Status is
  text with a CHECK allowing **only Active, Cancelled, Returned**.
  Time/period, nonnegative money/deadlines, refund percent and enum CHECKs protect
  scalar invariants. Domain validators/planners remain authoritative for schedules,
  outcome uniqueness and lifecycle decisions; there is no clash exclusion constraint.
* Bookings use PostgreSQL's native `xmin` as a generated concurrency token.
  Work/scope indexes cover `(book_id,status)`, `(created_by_user_id,status)` and
  `(status,next_due_at)`. There is no separate application-maintained version token.
* Split rows have an indexed, nullable `split_from_booking_id` self-FK with
  `ON DELETE RESTRICT`; their CHECK requires SingleDate and equal period endpoints.
  Outcomes persist the **existing Domain `OccurrenceOutcome`**, including nullable
  `chargeLedgerEntryId`, `movedToBookingId` and `movedAt`. No persistence duplicate
  of the outcome or planner types exists.
* Ledger booking/date FKs are optional only for InitialGrant. Partial unique
  indexes enforce one InitialGrant per user and one `(booking_id,occurrence_date,kind)`
  per non-null booking. Charges are nonpositive and grants/refunds nonnegative,
  including valid zero amounts. Refunds have primary key `(booking_id,occurrence_date)`,
  nullable completion time/ledger FK, a unique completion ledger link and a
  `(status,completes_at)` index.
* Booking/ledger/refund/rule/history user FKs restrict deletion, as do financial
  and booking dependencies: deleting an Identity user cannot cascade financial
  history away. Optional book-author and profile-branch links use SET NULL.
  Unknown-user login failures may have a null `user_id`. Identity's credentials
  and catalog joins retain ordinary cascade cleanup.
* EF saves reject ledger updates/deletes and edits/deletes of published rule terms
  (only `is_current` may change). The partial unique current-rule index allows at
  most one current version. These EF guards do not replace database permissions;
  raw SQL must honor immutable history.

## API host and repositories (M8)

The host uses the same EF/Npgsql/NodaTime configuration as design time. It registers
`IClock` as `SystemClock.Instance`, open-generic `IRepository<>`, `IUnitOfWork` and
the three specialized lock/allocation repositories as scoped services. Controllers
serialize NodaTime ISO values and string enums. No duplicate domain/clash engine
or empty entity-specific repository wrappers are introduced.

From the repository root, configure the API using process environment variables:

```powershell
$env:ConnectionStrings__Default = '<your isolated PostgreSQL application connection string>'
$env:Cors__AllowedOrigins__0 = 'http://localhost:5173'
$env:Database__MigrateOnStartup = 'false'
$env:Auth__CookieSecure = 'None' # Explicit local HTTP development override only.
$env:Booking__LockTimeoutMs = '5000'
$env:Booking__LockBatchSize = '1000'
dotnet run --project src\LibraryBooking.Api -c Release --no-launch-profile -- --urls http://localhost:5080
# In another terminal:
Invoke-RestMethod http://localhost:5080/health
# Stop the host with Ctrl+C, then remove the process settings:
Remove-Item Env:\ConnectionStrings__Default,Env:\Cors__AllowedOrigins__0,Env:\Database__MigrateOnStartup,Env:\Auth__CookieSecure,Env:\Booking__LockTimeoutMs,Env:\Booking__LockBatchSize -ErrorAction SilentlyContinue
```

Alternatively, set API user-secrets and run in Development:

```powershell
dotnet user-secrets set 'ConnectionStrings:Default' '<your isolated PostgreSQL application connection string>' --project src\LibraryBooking.Api
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:Auth__CookieSecure = 'None' # Local HTTP only.
dotnet run --project src\LibraryBooking.Api -c Release --no-launch-profile -- --urls http://localhost:5080
Remove-Item Env:\ASPNETCORE_ENVIRONMENT,Env:\Auth__CookieSecure -ErrorAction SilentlyContinue
```

API, Infrastructure's design-time factory and the integration tests intentionally
have separate user-secrets IDs. Environment variables override user-secrets.
`Database__MigrateOnStartup=true` opts into applying migrations before serving;
the default is false and `/health` never creates or migrates schema. Prefer an
explicit deployment migration step. M9 always seeds only Community/Admin roles
after optional migrations and before serving requests. Seeding uses a transaction
and database-local advisory lock, is idempotent across concurrent hosts, and
fails startup if connectivity/schema/Identity initialization fails. Thus an
unmigrated database with migration disabled cannot start the host.

`GET /health` checks PostgreSQL connectivity, returning 200 `{"status":"Healthy"}`.
An unreachable database returns HTTP 503 ProblemDetails with
`code=database_unavailable` and `databaseStatus=Unhealthy`, not a successful liveness
placeholder. This checks connectivity, not whether schema or seed data is ready.
There is no public exception/diagnostic test controller.

CORS defaults to **no allowed origins**. Configure each exact HTTP(S) origin with
`Cors__AllowedOrigins__N`; paths, trailing slashes and wildcard hosts are rejected.
Configured origins permit credentials; an unconfigured origin gets no CORS allow
header. Exception responses are ProblemDetails with a safe `code` and no SQL,
connection strings or exception messages: PostgreSQL 55P03 → 409 `lock_timeout`,
40P01/40001 → 409 `deadlock`, EF concurrency/23505 → 409 `concurrent_update`,
allocator overflow → 409 `sequence_exhausted`; unexpected errors → 500
`internal_error`. Keep EF sensitive-data logging disabled.

### Repository and transaction contract

* `GetByIdAsync(object[] keys)` uses EF Find: it returns a **tracked** entity and
  respects already-tracked changes. Composite keys are supplied in EF model order.
  `Query()` is explicitly `AsNoTracking`; use `Update` to persist detached edits.
  Add/AddRange/Update/Remove do not save or start transactions.
* `BeginTransactionAsync` opens Read Committed and sets transaction-local
  `lock_timeout` from positive `Booking:LockTimeoutMs` (default 5000).
  `SaveChangesAsync` can flush intermediate generated IDs; `CommitAsync` saves
  remaining changes and commits. Nested transactions are rejected. Explicit
  rollback, failed commit and asynchronous disposal roll back and clear tracked
  state, including entities whose intermediate saves had already succeeded.
* All specialized methods require an **existing transaction**. They never open
  independent transactions. Lock before mutating rows. Book locks deduplicate and
  sort IDs, then issue parameterized `ORDER BY id FOR UPDATE` in batches of positive
  `Booking:LockBatchSize` (default 1000), with optional `SKIP LOCKED`.
  There is **no total book-count cap**. Missing/skipped rows are omitted; callers
  must check the returned set. Locked rows are tracked and refreshed from the
  database, including original values, so stale prices cannot survive a lock.
  Dirty tracked lock rows are rejected rather than silently discarding edits.
* The current rule row is locked `FOR SHARE`, allowing concurrent creators but
  blocking a rules version switch. A version switch while waiting is handled with
  a fresh statement snapshot. Its returned tracked state is refreshed; no current
  row returns null. Future services compare the locked terms with preview
  snapshots and call the existing Domain validators/clash checker.
* Creation lock order is book IDs ascending → current rule → reference dates
  ascending. Edit order is book → booking → reference dates. Later services own
  the clash check and all-or-nothing transaction; they are not implemented in M8.

### Transactional reference allocation and split handoff

`booking_reference_sequences` has a date primary key and nonnegative `last_value`.
`IReferenceNumberRepository.AllocateAsync` takes `(LocalDate date, int count)`
requests, coalesces repeated dates and reserves blocks in ascending date order
with a parameterized transactional UPSERT. Dates are the booking **owner-zone**
calendar dates; each date has one global counter shared by owners, not a separate
counter per user. It returns date-keyed lists of Domain-formatted
`BK{yyyyMMdd}{counter:D5}` values, beginning at one; a new date restarts at one.
Counts must be positive and dates must be ISO years 0001–9999. Counter values above
99,999 are guarded without integer wraparound; exhaustion immediately rolls back
the entire transaction, including blocks reserved for earlier dates and other
saved changes. Previously tracked counters are reloaded.

There are **no PostgreSQL sequences** for booking references. Allocation happens
after book/rule or booking locks and the clash check, **before inserting** bookings.
Rollback restores counters as well as inserts, so rolled-back allocations do not
consume references. The caller must commit the allocated rows in the same
transaction (do not allocate and commit unused references).

M6's `PendingSplitRow`/`PendingMovedOutcome` deliberately contain no invented IDs.
In an edit transaction: settle and plan, check clashes, allocate references, insert
split entities and save for generated IDs, then call `MaterializeStub(realId)` and
persist those stubs on the original. Copy the original terms/library/owner snapshots
onto the split, and preserve its charged outcome's original ledger ID. That ledger
row continues to reference the **original** booking; do not reparent or recharge it.
All saves must share one transaction. Refunds on a split reference the split row,
while the charged outcome points back to the original charge. M7's FK/JSON model
supports this handoff without implementing the command or duplicating domain policy.

## Authentication (M9)

All API controllers require authentication by default. Exceptions are `/health`,
`GET /api/auth/antiforgery`, `POST /api/auth/register`, `POST /api/auth/login` and
`GET /api/auth/demo-accounts`. Unknown routes also receive the fallback auth
challenge when anonymous. Production contains no role/admin test probes.

| Endpoint | Contract |
|---|---|
| `GET /api/auth/antiforgery` | Anonymous or authenticated: sets an HttpOnly antiforgery cookie and returns `{requestToken}`; not cacheable. |
| `POST /api/auth/register` | `{email,password,name,dateOfBirth,bio?,branchId?,favoriteGenreIds?}`; DOB is ISO `yyyy-MM-dd`. Returns 201 `MeDto`, signs in, Location `/api/auth/me`. |
| `POST /api/auth/login` | `{email,password}`; returns 200 `MeDto` and signs in, or generic 401 `invalid_credentials`. |
| `POST /api/auth/logout` | Authenticated, no body; returns 204, deletes the browser cookie and revokes **all sessions for this user**, including copied cookies. |
| `GET /api/auth/me` | Authenticated: 200 `{id,email,name,roles[]}`. |
| `GET /api/auth/demo-accounts` | Anonymous, non-cacheable; `[]` in M9 because no demo credentials/accounts exist yet. M10 owns demo configuration/seeding; setting `Demo__ShowCredentials` alone cannot manufacture credentials. |

Registration uses standard Identity email/username normalization, unique email
validation and its default password policy (minimum 6 characters and digit,
lowercase, uppercase, non-alphanumeric requirements). Name/DOB/email/password are
required, DOB cannot be future, and supplied branch/genre IDs must exist. Duplicate
genre IDs are coalesced. Unknown request fields are rejected, including roles,
balance, IDs, hashes and security stamps. Clients never assign privileges or funds.
Identity validation failures return 400 ProblemDetails with `code=validation` and
`errors`; duplicate normalized usernames are also handled when concurrent inserts
race. There are no top-up/payment endpoints.

User creation, exclusive Community membership, optional favorites, exactly one
USD +1000 InitialGrant and Registered history share one database transaction.
Identity or ledger failures roll back every row; sign-in happens only after commit.
The existing unique user-role index prevents dual Community/Admin membership.
No administrator, catalog or demo users are created in M9. Server role assignment
is authoritative; scoped `ICurrentUser` exposes the validated user ID/role checks.
Cookie principals and security stamps are revalidated on **every request** so
logout revocation and server-side role changes take effect immediately (this adds
Identity database reads). Protected anonymous requests return JSON 401
`unauthenticated`, role denial JSON 403 `forbidden_role`, never redirects.
Wrong-password and unknown-user login responses share the same generic message;
unknown users also perform password-hash verification, without recording the
attempted email. No custom lockout or persistent-login policy is added.

`user_login_events` records Registered, successful Login, LoginFailed and successful
Logout using DI `IClock`, the user ID (null for unknown-user failures), connection
IP and User-Agent (bounded to 512 characters, null when absent). It does not record
request bodies, attempted passwords/email, Cookie/Authorization headers or tokens.
Keep EF sensitive-data logging and HTTP body/header logging disabled. Validation
and antiforgery rejection do not count as credential attempts.

### Cookie configuration and proxy assumptions

Both `LibraryBooking.Auth` and `LibraryBooking.Antiforgery` are HttpOnly,
host-only, path `/` cookies. Auth is a nonpersistent session cookie; Identity's
default ticket lifetime/sliding renewal applies. Defaults:

```powershell
$env:Auth__CookieSameSite = 'Lax' # Strict, Lax or None
$env:Auth__CookieSecure = 'Always' # Always, SameAsRequest or None
# Cross-site HTTPS deployment:
$env:Auth__CookieSameSite = 'None'
$env:Auth__CookieSecure = 'Always'
$env:Cors__AllowedOrigins__0 = 'https://your-frontend.example'
```

`SameSite=None` requires `Secure=Always`; insecure/invalid combinations fail
startup. Use `Secure=None` **only for explicit local HTTP development**. SameSite
does not replace antiforgery validation. Prefer same-site HTTPS deployment;
browsers may still block third-party cookies for cross-site deployments.

Kestrel must see HTTPS in production (terminate TLS at Kestrel, or explicitly
configure trusted-proxy forwarded-header middleware **before authentication**).
This host intentionally does not trust arbitrary forwarded headers. TLS termination
with plain HTTP to Kestrel needs that deployment-specific trusted-proxy setup;
otherwise Secure=Always antiforgery issuance rejects HTTP. Connection IP history
is the direct peer unless trusted forwarding is configured. Persist/share
ASP.NET Data Protection keys securely across production restarts/instances.

### Frontend antiforgery protocol (M21 handoff)

Every unsafe controller request, **including anonymous registration and login**,
must include an ASP.NET antiforgery cookie plus matching `X-CSRF-TOKEN` header.
Same-origin `credentials` alone is not protection. Missing, forged, mismatched
or stale tokens return 400 ProblemDetails `csrf_invalid` without mutation.
Authorization runs first, so anonymous logout remains 401 rather than a CSRF 400.

1. Fetch `/api/auth/antiforgery` with `credentials: "include"`.
2. Keep the returned request token in memory; send it as `X-CSRF-TOKEN` with
   JSON POST/PUT/PATCH/DELETE and `credentials: "include"`.
3. Fetch a **new token after registration/login/logout**: tokens are bound to
   the current identity. Never persist auth/antiforgery secrets in localStorage.
4. On startup call `/api/auth/me` to restore UI state; a 401 means logged out.

Minimal browser client (base is empty for same-origin/Vite proxy):

```javascript
const base = "";
async function mutate(path, body) {
  const tokenResponse = await fetch(`${base}/api/auth/antiforgery`, {
    credentials: "include", cache: "no-store"
  });
  if (!tokenResponse.ok) throw new Error("Cannot obtain antiforgery token");
  const { requestToken } = await tokenResponse.json();
  return fetch(`${base}/api${path}`, {
    method: "POST", credentials: "include",
    headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": requestToken },
    body: body === undefined ? undefined : JSON.stringify(body)
  });
}
// mutate("/auth/register", {email, password, name, dateOfBirth, favoriteGenreIds: []});
// mutate("/auth/login", {email, password});
// fetch(`${base}/api/auth/me`, {credentials: "include", cache: "no-store"});
// mutate("/auth/logout");
```

For cross-origin clients configure the exact frontend origin, never `*`;
CORS permits credentials, all methods and the antiforgery header. OPTIONS
preflights are handled before authentication/antiforgery checks. A permitted
origin does not bypass token verification.
