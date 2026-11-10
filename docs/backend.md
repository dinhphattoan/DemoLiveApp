# Backend

## Persistence (M7)

`src\LibraryBooking.Infrastructure` references Domain and contains the EF Core 10 /
Npgsql model, extended Guid-keyed ASP.NET Core Identity user, and the CLI-generated
`Initial` migration. It does not contain an API host, repositories, commands, seed
data, or a settlement worker; those belong to later milestones.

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

Never put credentials in checked-in configuration or SQL. For future runtime DI,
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
  user-role index enforces at most one role per user. Assigning Community/Admin
  and guarding the last admin remain later command responsibilities.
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

### Transaction handoff (not implemented in M7)

`booking_reference_sequences` has a date primary key and nonnegative `last_value`.
The later allocator must reserve blocks transactionally, in ascending date order,
after book/rule or booking locks, and roll back on values exceeding 99,999.
It must assign real non-null references **before inserting** bookings; rollback
must undo both the sequence update and booking/split inserts.

M6's `PendingSplitRow`/`PendingMovedOutcome` deliberately contain no invented IDs.
In an edit transaction: settle and plan, check clashes, allocate references, insert
split entities and save for generated IDs, then call `MaterializeStub(realId)` and
persist those stubs on the original. Copy the original terms/library/owner snapshots
onto the split, and preserve its charged outcome's original ledger ID. That ledger
row continues to reference the **original** booking; do not reparent or recharge it.
All saves must share one transaction. Refunds on a split reference the split row,
while the charged outcome points back to the original charge. M7's FK/JSON model
supports this handoff without implementing the command or duplicating domain policy.
