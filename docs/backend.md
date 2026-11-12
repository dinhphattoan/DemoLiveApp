# Backend

## Persistence (M7)

`src\LibraryBooking.Infrastructure` references Domain and contains the EF Core 10 /
Npgsql model, extended Guid-keyed ASP.NET Core Identity user, and the CLI-generated
`Initial` migration. M8 adds the controller-based `LibraryBooking.Api` host and
repositories. M9 adds Identity authentication, exclusive roles and registration
grants. M10 adds catalog/demo seed data and profiles. M11 adds booking preview,
creation and active-rule endpoints. M13 adds roster, booking detail and own-history
queries; edits and persisted settlement remain later milestones. There is no
manual-return endpoint.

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
* Booking references are required `varchar(20)` with a unique composite index on
  `(reference_number,book_id)`, allowing the books in one save to share a reference. Status is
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
  row returns null. M11 compares locked prices/rules to the preview's accepted
  values and snapshots only the locked values.
* Creation lock order is book IDs ascending → current rule → Active-booking reads
  → reference dates ascending. Edit order is book → booking → reference dates.
  M11 applies the existing Domain temporal, expansion, pricing and clash engines;
  it does not add a database exclusion constraint.

## Booking preview and create (M11)

All booking routes require the authenticated `Community` role. Admins are
read-only and receive 403. Mutations use the existing antiforgery header
`X-CSRF-TOKEN`.

`POST /api/bookings/preview` takes the create request below and is advisory,
unlocked, and non-persistent. Its 200 response is
`{terms,books,insideDeadline}`. Each preview book includes its ID/title,
server library ID/name/IANA zone, hourly and rounded occurrence prices, raw
expanded date count, first at most 10 dates, and first cancellation deadline.
`insideDeadline` lists every violating `{bookId,bookTitle,date,startTime,endTime,
deadlineUtc}` from the current rule set.

`POST /api/bookings` accepts:

```json
{
  "bookIds": [1, 2],
  "startTime": "14:00:00",
  "endTime": "15:00:00",
  "schedule": {
    "type": "SingleDate",
    "periodStart": "2026-11-12",
    "periodEnd": "2026-11-12"
  },
  "remark": "optional",
  "acceptedRuleSetVersion": 1,
  "acceptedPrices": { "1": 10.00, "2": 12.50 },
  "acceptedTerms": true
}
```

`bookIds` must contain at least one positive ID; duplicates are deduplicated and
there is no count cap. A schedule period may span at most 366 inclusive dates.
The response is 201 `{bookings:[CreatedBookingDto]}`. Each row includes the
reference, book/library snapshots, owner-zone ID, times/schedule, empty
`removedDates`, `Active` status, snapshotted hourly price/currency/rule terms,
rounded occurrence price and creation instant. `acceptedTerms` is required;
client-supplied snapshot fields are ignored. Price and global rule terms are
reloaded after the sorted book locks and current-rule `FOR SHARE` lock. A
mismatch returns 409 `terms_changed` with `current:{terms,books}` and persists
nothing.

Creation rejects malformed/empty expansions and owner-zone past occurrences
with 400 `validation`, `errors` keyed by field. It rejects every occurrence at
or inside the cancellation deadline, including equality, with 400
`inside_cancellation_deadline`, `errors.dates`, and a `dates` array containing
all offending book/date/time/deadline values. No charge is created at booking
time. `acceptedTerms:false` returns 400 `terms_not_accepted`; missing books
return 404 `not_found`. It checks every requested Active-booking clash with the Domain
`ClashChecker`; 409 `clash` is `{code:"clash",saved:false,conflicts:[...]}` and
includes all dates and the conflicting reference/name. No references or booking
rows are consumed on validation or clash failure.

The create transaction locks distinct book IDs in ascending batches, reloads
terms under lock, queries only Active rows for requested books, allocates one
`BK{owner-local-YYYYMMDD}{counter:00001}` reference for the entire save, then
inserts all bookings with that reference and commits. The library zone of the
lowest selected book ID determines the reference date, including cross-zone
selections; each booking retains its own library zone for scheduling. Separate
saves receive separate references. All references and rows roll back together
on any failure. Reference search returns all the save's matching books through
the normal paged roster. Edit-generated split bookings still receive their own
references.

Apply the `SharedBookingReferences` EF migration before deploying this behavior.
It replaces the old reference-only unique index with `(reference_number,book_id)`.
Existing unique references already satisfy the new constraint, so no booking
data rewrite is needed: IDs, references, financial links and sequence counters
remain unchanged. Historical saves have no persisted batch identifier, so do not
infer groups from timestamps or automatically merge old references. Downgrading
after shared references have been created requires an explicit data reconciliation;
the old unique index will otherwise reject the downgrade rather than rewrite data.
`GET /api/bookings/active-rules?bookIds=...` and
`POST /api/bookings/active-rules/query` support advisory pre-checks for
authenticated Community users. They return only Active rules for requested
books, including removed dates, effective instant and unresolved future frozen
occurrences; they do not return ledger rows or private outcome data.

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
| `GET /api/auth/demo-accounts` | Anonymous, non-cacheable; `[{email,password,role}]` only when both `Seed__Demo` and `Demo__ShowCredentials` are true, otherwise `[]`. Only configured demo entries whose stored email/password/exclusive role still match are returned. |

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

## M10 opt-in catalog and demo initialization

Defaults are `Seed:Reference=false`, `Seed:Demo=false` and
`Demo:ShowCredentials=false`. Role initialization remains unconditional. Startup
applies migrations only with `Database:MigrateOnStartup=true`, then initializes
roles, reference data and demo accounts, in that order. No booking, charge,
refund or booking-reference rows are seeded in M10.

| Process setting | Meaning |
|---|---|
| `Seed__Reference=true` | Idempotently insert the reference catalog. No account is created. |
| `Seed__Demo=true` | Idempotently create the four accounts, grants and global rule v1. Independent of the catalog flag. |
| `Demo__Passwords__admin` | Required runtime password for `admin` / `admin@demo.local`, exclusive `Admin`. |
| `Demo__Passwords__alice` | Required runtime password for `alice` / `alice@demo.local`, exclusive `Community`. |
| `Demo__Passwords__bob` | Required runtime password for `bob` / `bob@demo.local`, exclusive `Community`. |
| `Demo__Passwords__carol` | Required runtime password for `carol` / `carol@demo.local`, exclusive `Community`. |
| `Demo__ShowCredentials=true` | Explicitly publish those enabled demo credentials on the anonymous login-page endpoint. Leave off outside an intentional demo. |

Supply passwords through process configuration, not files checked into source
control, command output or logs. There are **no fallback passwords**. The four
names/email addresses above are this milestone's explicit convention (the plan
names the users but does not prescribe their email domains). Enabling demo
seeding requires all four nonblank passwords; missing configuration fails startup
with the missing **setting name only**, before catalog/demo writes. Identity's
password policy applies, and rejected passwords are never included in errors.
`Demo:ShowCredentials` alone does not seed users or reveal credentials.
The demo endpoint is `no-store`; changed passwords/roles are not advertised.
Do not enable request/response-body or sensitive EF logging in demo mode.

Fresh catalog counts: **3 branches**, each with JSONB facilities; **4 libraries**
(two `Asia/Ho_Chi_Minh`, one `America/New_York`, one `Europe/London`);
**5 branch-library joins**, including Saigon Central in Central and Riverside;
**10 genres**, unique codes 1001–1010 and integer RGB colors; **40 book rows**
with **80 book-genre joins**, including Shared Horizons in all four libraries.
Demo USD hourly prices range from zero to 13.75. Same titles in different
libraries retain distinct book IDs.

Demo account initialization creates exactly **4 users, 4 exclusive memberships,
4 USD +1000 InitialGrants and 4 Registered events**. The shared
`AccountProvisioner` is also used by public registration: Identity creation,
membership, deduplicated favorites, grant and event belong to the caller's
transaction. Sign-in remains after public registration's commit.
Demo seeding is one transaction and never resets an existing account's password,
role, profile or grant. A conflicting existing account fails safely. Reruns check
the configured accounts rather than awarding new grants.

Global rule **v1** is created with the demo admin as its required creator FK:
**1440 minutes** cancellation deadline, `RefundOnCancellation`, **50%** refund,
**48 hours** completion, current=true. Thus reference-only initialization does
not invent an administrator or a rule with a fake creator. Enable both seed flags
for the complete M10 demo. Existing rule versions/terms are never overwritten.
Each seeder uses a transaction-scoped PostgreSQL advisory lock for concurrent
startup idempotency; catalog reruns insert missing seed rows/joins but leave
existing catalog values and non-seed data alone.

## M10 reference/catalog protocol

All endpoints below require either authenticated role. They expose no account
emails, profiles or Identity data. GETs do not require a CSRF token.

| Endpoint | JSON response |
|---|---|
| `GET /api/branches` | `[{id,name,facilities:string[],libraryIds:int[]}]` |
| `GET /api/libraries?branchIds=1&branchIds=2` | `[{id,name,timeZoneId,nowLocal,branchIds:int[]}]`; `nowLocal` is a NodaTime ISO local date-time in that library's zone, derived from DI `IClock`. |
| `GET /api/genres` | `GenreDto[]`: `{id,name,category,code,color}`; color is a 24-bit RGB integer. |
| `GET /api/books?branchIds=1&libraryIds=1&genreIds=2&q=horizons&skip=0&take=30` | `Page<BookDto>` described below. |
| `GET /api/books/ids?branchIds=1&libraryIds=1&genreIds=2&q=horizons` | Ascending distinct `int[]` of **all** matches, without paging/selection/total-book caps. |

`BookDto` is
`{id,title,author,version,libraryId,libraryName,timeZoneId,hourlyPrice,genreIds,genres:GenreDto[]}`.
Prices are decimal demo USD; M11 preview/create uses locked snapshot terms.
`Page<T>` is `{items:T[],total,skip,take,hasMore,nextSkip}`. The default page is 30;
`skip>=0`, `1<=take<=100`. This bounds a **page**, not the matching collection.
`total` counts all matches before paging, `hasMore` compares the actual returned
count with total and `nextSkip` is null when exhausted. A skip beyond total returns
an empty page. Books, IDs, options and nested genre/branch/library ID lists have
stable ascending ID ordering.

Use **repeated query keys**, not comma-separated lists, for multiple selections.
Omitted lists mean no filter; duplicates are coalesced semantically. Blank,
malformed, nonpositive and unknown IDs are 400 ProblemDetails with
`code=validation` and field-keyed `errors`; unknown IDs use `not_found`,
nonpositive IDs and invalid paging ranges use `out_of_range`. Invalid numeric
binding/overflow also uses the existing validation ProblemDetails protocol.
Valid but incompatible branch/library selections return no matches, not an error.
`q` is trimmed, case-insensitive literal **substring** search of title or author;
blank means no text filter (`%`/`_` are not wildcard operators).

Filters are **OR within** branch/library/genre groups and **AND between** groups
and text search. Selected branches narrow libraries by union. Book queries use
existence subqueries, so libraries shared by two branches and books with multiple
matching genres do not duplicate book IDs or inflate totals. No branch or library
filter means all eligible libraries/books.

## M10 self-service profile

`GET /api/profile` returns
`{name,email,age,dateOfBirth,bio,branchId,favoriteGenreIds,favoriteGenres:GenreDto[],createdAt,updatedAt}`.
`PUT /api/profile` accepts **only**
`{name,dateOfBirth,bio?,branchId?,favoriteGenreIds?:int[]}` and returns the same
profile after a successful 200 save. Name and DOB are required. DOB uses ISO
`yyyy-MM-dd`, years 1–9999, cannot be future; age is computed as NodaTime complete
years against **UTC today from IClock**, not a client/local calendar. GET derives
age even when a birthday has passed since the last write; saves also update the
stored derived age. NodaTime's leap-day anniversary convention applies.

Email, age, created/updated dates, user ID, username, roles, funds and all security
fields are not accepted as editable fields; unmapped body fields return 400
`validation`, not silent mass assignment. The target user comes exclusively from
validated `ICurrentUser`/Identity, never a body/query/route owner ID. There is no
other-user profile endpoint or role-based profile escalation. Both roles may edit
their own profile; this does not change their booking/admin authorization.

Branch and favorite genre references must exist; invalid references return field
errors with `not_found`. Validation, editable-field updates, favorite-join
removal/addition and `updatedAt=IClock` are transactional. Duplicate favorites
are coalesced; replacing/removing all favorites and clearing a nullable branch
are supported. Immutable account fields and `createdAt` are preserved.
Profile responses are `no-store`. PUT requires the same credentialed cookie plus
fresh `X-CSRF-TOKEN` protocol as auth POSTs (set `method:"PUT"` in the example
client). Anonymous requests return 401 before CSRF, invalid/missing tokens return
400 `csrf_invalid`; role-protected endpoints elsewhere retain 403
`forbidden_role`. Booking preview/create is documented separately below.

## M13 roster, detail and own-history queries

These are authenticated, `no-store` GETs for **both** roles, without CSRF tokens.
They never write bookings, outcomes, ledger entries, refunds or reference counters.
The existing Community-only restrictions on preview/create/active-rule routes are
unchanged. No edit, cancel, settlement or manual-return endpoint is added by M13.

| Endpoint | Response |
|---|---|
| `GET /api/roster?branchIds=&libraryIds=&genreIds=&ref=&from=&to=&skip=0&take=30` | `{sections:LibrarySectionDto[]}` |
| `GET /api/roster/libraries/{libraryId}?…&skip=30&take=30` | One `LibrarySectionDto`; 404 when the library is absent or excluded by library/branch filters. |
| `GET /api/bookings/{id}` | Whole `BookingDetailDto`, not an occurrence; 404 for an unknown positive ID. |
| `GET /api/bookings/mine?status=All&skip=0&take=30` | `Page<BookingSummaryDto>` for the authenticated owner exclusively. |

### Roster filtering, dates and paging

Repeated ID keys, OR within a group, AND between groups, and validation rules
match the catalog endpoints. With no library selection, selected branches choose
their union of libraries; with neither, **all** libraries are included. Explicit
library selection is intersected with the selected branches. There is one section
per eligible library, including sections with zero matching books. Genre and
reference filters narrow books, not section visibility.

The optional positive `bookId` filter selects a single book before paging and
counts, including books beyond the ordinary first page. Unknown IDs, or a book
outside the library specified in the per-library route, return a `bookId`
validation error. The monthly book calendar uses this filter with an explicit
month window.

`ref` is a trimmed, case-insensitive, literal **prefix** of a booking reference
(maximum 20 characters; blank means no reference filter). A nonblank reference
filter requires a matching booking for a book and shows only matching bookings'
chips. That existence match is independent of the date window: the matched book
still appears with no chips when its matching booking is outside the window.
Without a reference filter, books with **no bookings at all** are included.
Different book IDs remain different rows, even with identical titles. M2M filters
use existence predicates, so shared libraries/multiple genres never multiply rows.

Supply `from` and `to` **together**, as ISO `yyyy-MM-dd` calendar dates. Both ends
are inclusive; one date is valid, and at most **31 calendar dates** are allowed
(`to-from <= 30`). Past windows are allowed for historical/frozen occurrences.
Explicit date labels apply unchanged in every booking's snapshotted owner zone;
they are not viewer-zone instants. With neither supplied, each booking uses
**today through today+6 in its own snapshot IANA zone** at the captured `IClock`
instant. Libraries across the date line can therefore have different default
date labels. Later library-zone/name changes do not rewrite booking snapshots.
Library-section metadata describes the current library; detail metadata describes
the booking's original snapshot. Viewer timezone headers do not affect either.

Paging applies to **books independently within each section**, never to chips:
default 30, `skip>=0`, `1<=take<=100`. Library and book ordering is ascending ID.
`totalBooks` counts filtered books before paging, and `hasMore` compares the actual
page with that total. The per-library route supports See more without reloading
other sections. Skips beyond total return an empty books array and `hasMore=false`.
No matching-book or selected-book cap is introduced.

```text
LibrarySectionDto {
  libraryId, libraryName, timeZoneId, totalBooks, hasMore,
  books: [{ bookId, title, genreIds: int[], entries: [{
    bookingId, referenceNumber, date, startTime, endTime,
    isMine, ownerName, state: Upcoming|InProgress|Returned
  }] }]
}
```

Entries are ordered by date, start time, then booking ID. `isMine` supports the
BookedByMe/BookedByOther legend; `ownerName` is null for mine and the allowed name
for others. No email, price, charge, refund or raw outcome is in a roster entry.

All recurrence/removal/frozen/moved/effective-cutoff decisions use the **same
Domain Expander** as clash checking. Frozen occurrences use their stored times
and instants, including dates outside an edited period; moved stubs generate no
chip, while their actual split rows do. Removed/cancelled dates and unstarted
dates removed by whole cancellation do not occupy the roster. Already-held
historical occurrences can still show Returned chips, including after a
whole cancellation; this is history, not a reservation of a future date.
`now < start` is Upcoming, `start <= now < end` is InProgress, and `now >= end`
is Returned. No manual return is needed.

Book paging/counting is server-side. Book genres and candidate bookings/owner
names are loaded in batches for the **visible book page**, not one query per
library/book. Candidate SQL intersects the requested period **or frozen JSONB
dates**, so moved-period history is not lost and unrelated old history is not
expanded. Each roster expansion is bounded by the requested window.

### Whole-row detail and visibility

```text
BookingDetailDto {
  id, referenceNumber, bookId, bookTitle, libraryId, libraryName, timeZoneId,
  startTime, endTime, schedule, removedDates, effectiveFrom,
  status: Active|Cancelled|Returned, cancelledAt, remark, createdAt,
  owner: {id,name}, isMine,
  terms?, occurrencePrice?,
  nextOccurrences: [{date,startTime,endTime,startUtc,endUtc,deadlineUtc,state,charged?}],
  outcomes?, isEditable,
  splitFrom: {id,referenceNumber}|null,
  splitInto: [{id,referenceNumber,date}]
}
```

Only the owner receives `terms`, `occurrencePrice`, raw `outcomes` and the
per-occurrence `charged` flag; those properties are **omitted**, not serialized
with private values, for everyone else (including non-owner Admins).
`terms` contains the original rule-set version, deadline/refund policy and
currency, never current catalog/rule values. Raw outcomes are ordered by date.
All readers get only the allowed owner ID/name, never email/Identity fields.
Split links are fetched from actual parent/child rows and expose only IDs,
references and the child's date, not outcomes or financial details.
`isEditable` requires the current Community owner, Active status and no
`splitFromBookingId`. Admins and other owners are always read-only; charged fixed
split rows are never editable. This flag does not introduce edit endpoints.

`nextOccurrences` has at most ten not-yet-ended occurrences, including in-progress
ones, in owner-date order. Expansion starts at owner today, uses bounded 31-date
chunks and stops after ten; it never expands the booking's entire past history.
Dates/times, schedule and removed dates still describe the **whole original row**.
There is no occurrence-ID detail endpoint or manual-return action.

### Own history and settlement integration boundary

`BookingSummaryDto` contains
`{id,referenceNumber,bookId,bookTitle,libraryId,libraryName,timeZoneId,startTime,endTime,schedule,status,createdAt,splitFrom}`.
History accepts exactly `Active`, `Cancelled`, `Returned`, or `All` (default);
**Completed is invalid**. It filters on the stored three-value booking status,
orders by `createdAt DESC,id DESC`, then pages in SQL. Total/hasMore/nextSkip have
the same meaning as catalog pages. Empty history is
`{items:[],total:0,skip:0,take:30,hasMore:false,nextSkip:null}`.
The owner scope always comes from Identity; supplied `userId`, `ownerId` or other
unrecognized identifiers cannot change it. Admin history is still self-only.

M13 projects **occurrence** state from the clock; it does not pretend to have
persisted settlement. Whole-row status and owner outcomes remain the stored
values until synchronous settlement (M14) and read/background catch-up (M15)
exist. In particular a stale Active row can already have a Returned roster chip.
The read services mark explicit catch-up insertion points: visible book IDs
before roster booking reload, current owner before history status/count/page,
and requested booking ID before detail reload. There is no fake/no-op settlement
service and no financial write on GET in this milestone.

Malformed filters, dates, partial/inverted/over-31-date windows, unknown filter
IDs, invalid status and invalid numeric/range paging return structured 400
`ValidationProblemDetails` (`code=validation`, field-keyed `errors`). Numeric
binding overflow also returns 400. Anonymous callers receive 401 before query
execution; GETs require no antiforgery header.

## Booking mutations and synchronous settlement (M14)

Community-only booking commands are:

```text
PUT  /api/bookings/{id}/time         {startTime,endTime}
PUT  /api/bookings/{id}/schedule     {schedule}
POST /api/bookings/{id}/cancel-date  {date}
POST /api/bookings/{id}/cancel       {}
```

Successful requests return `EditResultDto`:
`{changed,message,booking:BookingDetailDto,splitBookings:[{id,referenceNumber,date,startTime,endTime}]}`.
Non-owners receive 403, missing IDs receive 404, invalid/planner outcomes return
400 with a stable `code` and field-keyed errors, and clashes return 409
`{code:"clash",saved:false,conflicts:[ConflictDto]}`. The owner and role are
checked after locking the book and then booking. A failed planner or clash
rolls back settlement, edits, new split rows and sequence allocations together.

The synchronous settlement core uses the domain `SettlementPlanner` while the
book and booking locks are already held by a command, or in one transaction
per ID after acquiring those locks in the same order. Charge/refund-completion
ledger keys are protected by database uniqueness, amounts use decimal cents,
outcomes reference their charge rows, refunds complete once, and returns are
recorded at the scheduled end instant. No user return endpoint exists.

Time/schedule edits preserve the existing booking ID, reference and terms
snapshot. The planner freezes started occurrences and atomically splits each
charged, not-started occurrence into an Active fixed `SingleDate` child. The
child gets a reference allocated by owner-zone date, preserves the charged
outcome and terms, and links to its source; a `movedToBookingId` stub on the
source suppresses that date. Split children cannot be edited but can be
cancelled. Cancellation does not clash-check. Before-deadline cancellations
are free; late cancellations settle the charge and apply the booking's
original refund policy. Whole cancellation preserves status precedence for
an in-progress occurrence.

## Background and read-time settlement (M15)

The hosted `SettlementBackgroundService` polls bounded batches configured with
`Settlement:IntervalSeconds` (default 30) and `Settlement:BatchSize` (default
100). It selects due Active bookings and due InProgress refunds, then uses
per-booking transactions with book-before-booking locks and `SKIP LOCKED`.
Busy/background-failed rows are logged and retried on later ticks. Ledger
uniqueness and refund keys make repeated ticks idempotent.

Roster reads catch up due bookings for visible books; own-history and detail
reads catch up the authenticated owner's or requested booking's due rows.
Read catch-up uses the same book-before-booking order **without `SKIP LOCKED`**:
it waits for a concurrent command/settlement rather than returning a stale
success, and propagates settlement errors through sanitized API errors.
Roster occurrence state still derives from the injected clock.

In the `Testing` environment only, `GET /api/testing/clock` returns
`{now:Instant}`. `POST /api/testing/clock` accepts exactly one of
`{now:Instant}` or `{advance:Duration}`; advance accepts ISO-8601 duration
strings (for example `PT2H`) or a numeric number of seconds. POST requests need
the standard antiforgery token. Production and other environments return 404;
the adjustable clock is not registered outside Testing.

## Balance and administration (M17)

All responses are `Cache-Control: no-store`; JSON enum values are strings.
Pages have the common shape
`{items,total,skip,take,hasMore,nextSkip}`. `skip` defaults to `0`; `take`
defaults to `30` and is limited to `1..100`.

### Community balance and refund history

Community users can read only their own balance and ledger:

| Method and route | Result |
|---|---|
| `GET /api/balance` | `BalanceDto` with balance, recent charges, refunds in progress, and counts |
| `GET /api/balance/charges?skip=0&take=30` | Paged `ChargeDto` ledger history |
| `GET /api/balance/refunds?status=All&order=completesAsc&skip=0&take=30` | Paged `RefundDto` history |
| `GET /api/balance/refunds/{bookingId}/{yyyy-MM-dd}` | The caller's `RefundDetailDto`; 404 if missing and 403 if owned by another user |

`status` is `All`, `InProgress`, or `Completed`. `order` is `completesAsc`,
`completesDesc`, or `requestedDesc`. Invalid filters return 400 validation
problems. Charges include their stable ledger and booking IDs, reference,
occurrence date, positive display amount, and creation instant; `currentBookingId`
points to the split child if a charged occurrence was moved. Refund history
exposes only the caller's own booking references and amounts.

The JSON shapes are:

```ts
type BalanceDto = {
  balance: number; currency: string;
  recentCharges: ChargeDto[]; refundsInProgress: RefundDto[];
  chargeCount: number; refundInProgressCount: number;
};
type ChargeDto = {
  ledgerId: number; bookingId: number; currentBookingId: number;
  referenceNumber: string; occurrenceDate: string; amount: number; createdAt: string;
};
type RefundDto = {
  bookingId: number; referenceNumber: string; occurrenceDate: string;
  amount: number; chargeAmount: number; percent: number; requestedAt: string;
  completesAt: string; completedAt: string | null; status: "InProgress" | "Completed";
};
type RefundDetailDto = Omit<RefundDto, "bookingId" | "referenceNumber" |
  "occurrenceDate"> & { booking: { id: number; referenceNumber: string } };
```

`balance` is the sum of all ledger entries, including the initial grant. A charge
is exposed as a positive amount although its ledger amount is negative. Refund
amounts are positive. Currency values are USD and amounts are decimal cents
(maximum two decimal places).

### Administrator finance, rules, books and accounts

Every `/api/admin` route requires the exclusive `Admin` role; Community users
receive 403. Unsafe requests require the standard antiforgery token.

| Method and route | Result |
|---|---|
| `GET /api/admin/finance` | `{totalCharges,totalCompletedRefunds,net}` |
| `GET /api/admin/finance/transactions?kind=Charge&skip=0&take=30` | Paged `LedgerEntryDto`; optional exact `InitialGrant`, `Charge`, or `RefundCompleted` filter |
| `GET /api/admin/rules` | Current `RuleSetDto` |
| `PUT /api/admin/rules` | Creates and returns the next immutable rule version |
| `GET /api/admin/books?libraryId=1&skip=0&take=30` | Paged catalog/pricing `AdminBookDto` |
| `PUT /api/admin/books/{id}` | Updates the hourly price and returns `AdminBookDto` |
| `GET /api/admin/accounts?search=alice&skip=0&take=30` | Paged account list |
| `PUT /api/admin/accounts/{userId}/role` | Reassigns the exclusive role and returns the account |

`FinanceDto` is
`{totalCharges:number,totalCompletedRefunds:number,net:number}`; `net` is
charges minus completed refunds. Initial grants are excluded from all finance
totals. Transactions are ordered newest first, with descending ledger ID as a
stable tie-breaker, and include
`{ledgerId,kind,amount,currency,bookingId,occurrenceDate,createdAt,description}`.

`RuleSetDto` is
`{version,cancellationDeadlineMinutes,refundMode,refundPercent,refundCompletionHours,currency,createdAt}`.
The PUT body requires all four policy values:
`{cancellationDeadlineMinutes,refundMode,refundPercent,refundCompletionHours}`.
`refundMode` is `NoRefund` or `RefundOnCancellation`. A successful PUT locks the
current version and creates a new one; existing bookings retain their captured
rule version and terms.

`AdminBookDto` is
`{id,title,author,version,libraryId,libraryName,timeZoneId,hourlyPrice,genreIds}`.
The PUT body is `{hourlyPrice}`; the amount must be nonnegative and have at most
two decimal places. It is serialized against booking creation using the book
lock. Existing booking prices remain unchanged; only later bookings use the
new price.

`AdminAccountDto` is `{id,email,name,role}`. Search matches account name or
email. The role PUT body is `{role:"Admin"|"Community"}`. Role changes are
serialized and revoke the target's existing sessions by updating the security
stamp. An administrator cannot demote the last administrator (400
`last_admin`); invalid role values return a 400 validation problem. Account
responses never expose password hashes, security stamps, balances, or booking
history.

## Deterministic demo booking lifecycle (M18)

Booking seeding is a separate opt-in from reference and account seeding:

```text
Seed__Reference=true
Seed__Demo=true
Seed__Bookings=true
Demo__Passwords__admin=<runtime secret>
Demo__Passwords__alice=<runtime secret>
Demo__Passwords__bob=<runtime secret>
Demo__Passwords__carol=<runtime secret>
```

`Seed:Bookings=true` requires both `Seed:Reference=true` and `Seed:Demo=true`
and all four configured passwords. The booking flag defaults to false. The
seeder takes a PostgreSQL advisory lock and does nothing if the database already
contains any booking. It never resets credentials or changes the application
clock; the simulated lifecycle uses a separate `SeedClock`, initialized to UTC
midnight of real-now minus 28 days, and all bookings are created through the
normal booking command service.

The fixture exercises singles, daily/weekly/monthly recurrence, Alice and Bob
in multiple library time zones, a recurrence with a removed date, the same
title in separate libraries, a completed and an in-progress late-cancellation
refund, and an N2 split whose next occurrence is charged. Settlement advances
through the lifecycle and performs automatic returns. Split and charge
references use the normal sorted per-owner-date allocator. Do not enable this
flag on an existing user database if demo bookings are not wanted.

For Testing only, `GET /api/testing/clock` returns `{now:Instant}`.
`POST /api/testing/clock` accepts exactly one of `{now:Instant}` or
`{advance:Duration}`; advance can be an ISO-8601 duration such as `PT2H` or a
number of seconds. POST requires the antiforgery token in `X-CSRF-TOKEN`.
Production returns 404, and the Testing clock cannot affect the isolated seed
clock used during startup.
