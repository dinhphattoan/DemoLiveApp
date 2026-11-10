# End-to-end tests (Playwright)

Chromium-only smoke flows that drive the real React UI against the real API and a
real, disposable PostgreSQL 17 database.

## What a run does

1. Playwright starts two `webServer`s on isolated ports (`reuseExistingServer: false`):
   - **web**: the Vite dev server from `web/` on `E2E_WEB_PORT` (default 5177) with
     `VITE_API_BASE_URL` pointing at the API.
   - **api**: `scripts/start-api.ts` builds the API into `e2e/.api-build`
     (`--artifacts-path`, so other builds are untouched), creates the run's database
     `lb_e2e_<guid>`, then runs the API on `E2E_API_PORT` (default 5087) with
     `ASPNETCORE_ENVIRONMENT=Testing`, migrations on startup, reference and demo
     seeding, and freshly generated demo passwords (process env only). Booking demo
     seeding stays off, so the flows start from an empty booking table.
2. `global-setup.ts` moves the Testing-only adjustable clock to `E2E_CLOCK_START`
   (default `2028-01-03T03:00:00Z`, Monday 10:00 in Asia/Ho_Chi_Minh). Tests read
   the API clock, start the browser clock from it and advance both together.
3. `global-teardown.ts` drops the database (`DROP DATABASE … WITH (FORCE)`). If the
   API fails to start, the launcher drops the database it created before exiting.

Only the database name matching `lb_e2e_<32 hex>` is ever dropped, and only owned
child processes are stopped.

## Running

Prerequisites: Node 24, .NET SDK from `global.json`, `npm --prefix web ci`, and a
PostgreSQL server reachable with a role that can create databases.

```powershell
npm --prefix e2e ci
npx --prefix e2e playwright install chromium   # once per machine (add --with-deps on Linux CI)
$env:ConnectionStrings__TestAdmin = '<Npgsql maintenance connection string, e.g. Host=…;Username=…;Password=…;Database=postgres>'
npm --prefix e2e test
Remove-Item Env:\ConnectionStrings__TestAdmin
```

On Linux/CI use `export ConnectionStrings__TestAdmin=…` instead. Optional:
`E2E_API_PORT`, `E2E_WEB_PORT`, `E2E_CLOCK_START`, `E2E_SKIP_API_BUILD=1` (reuse an
existing `e2e/.api-build`), `E2E_API_START_TIMEOUT_MS`. `npm --prefix e2e run
typecheck` runs strict TypeScript checks.

## Flows

| Spec | Covers |
|---|---|
| `auth.spec.ts` | Demo credentials listed and used to sign in (Community → roster, Admin → finance); testing clock rejects missing/invalid antiforgery tokens and ambiguous bodies. |
| `booking.spec.ts` | Weekly create shows its reference and roster chips; second user's clash shows the modal with dates and the other reference; same title in another library books fine; inline errors for start ≥ end and a past date; a booking inside the 24-hour deadline is blocked with the dates modal. |
| `edit-cancel.spec.ts` | Weekly time edit keeps the reference and moves the chips; cancelling one date removes it and another user can book the freed slot. |
| `settlement.spec.ts` | Advancing past the deadline shows the charge on the balance; editing with a charged occurrence splits it (new reference, "Split from" link, Edit disabled, original moves to the new time); late-cancelling the split puts a 50% refund in progress; advancing past the end shows Returned. |
| `admin.spec.ts` | Admin price change applies only to new bookings (old snapshot kept); admin booking detail and roster are read-only. |
