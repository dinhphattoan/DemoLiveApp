# Library Booking System

A library book-booking system: ASP.NET Core Web API (net10.0, EF Core + Npgsql, Identity),
PostgreSQL 17, and a React + TypeScript + Vite + MUI frontend. The functional spec is in [Plan.md](Plan.md).

## Repository layout

| Path | Contents |
|---|---|
| `src\LibraryBooking.Domain` | Pure domain engine (NodaTime only) |
| `src\LibraryBooking.Infrastructure` | EF Core model, migrations, repositories, seeding |
| `src\LibraryBooking.Api` | ASP.NET Core Web API host |
| `tests\` | xUnit domain tests, API integration tests, shared fixtures |
| `web\` | Vite React TypeScript frontend |
| `e2e\` | Playwright end-to-end tests |
| `deploy\` | Dockerfiles and docker-compose |
| `docs\` | Per-area documentation |

## Prerequisites

- .NET SDK 10.0.x (pinned in `global.json`, `rollForward: latestFeature`)
- Node.js 24+
- PostgreSQL 17 on `localhost:5432`

## Setup

```powershell
dotnet tool restore                          # installs dotnet-ef from .config\dotnet-tools.json
dotnet build LibraryBooking.slnx -c Release
npm --prefix web ci
```

### PostgreSQL 17

Install PostgreSQL 17 and make sure it listens on `localhost:5432` with a `postgres` login.
The application database is `librarybooking`. Integration tests create and drop `lb_test_<guid>` databases.

### Secrets (never commit passwords)

Connection strings are supplied **only** through environment variables or `dotnet user-secrets`.
Replace `<your-password>` locally; do not write real values into any committed file.

```powershell
dotnet user-secrets set "ConnectionStrings:Default" "Host=localhost;Port=5432;Database=librarybooking;Username=postgres;Password=<your-password>" --project src\LibraryBooking.Api
dotnet user-secrets set "ConnectionStrings:TestAdmin" "Host=localhost;Port=5432;Username=postgres;Password=<your-password>" --project tests\LibraryBooking.Api.IntegrationTests
```

Or use environment variables (for example `ConnectionStrings__Default`).

### Run the demo locally

Create an empty `librarybooking` database first, using your PostgreSQL administration
tool. Enable migration and demo data in the API's user-secrets:

```powershell
dotnet user-secrets set "Database:MigrateOnStartup" "true" --project src\LibraryBooking.Api
dotnet user-secrets set "Seed:Reference" "true" --project src\LibraryBooking.Api
dotnet user-secrets set "Seed:Demo" "true" --project src\LibraryBooking.Api
dotnet user-secrets set "Seed:Bookings" "true" --project src\LibraryBooking.Api
dotnet user-secrets set "Auth:CookieSecure" "None" --project src\LibraryBooking.Api
# Set each password independently. Use strong, disposable demo-only passwords.
dotnet user-secrets set "Demo:Passwords:admin" "<admin-demo-password>" --project src\LibraryBooking.Api
dotnet user-secrets set "Demo:Passwords:alice" "<alice-demo-password>" --project src\LibraryBooking.Api
dotnet user-secrets set "Demo:Passwords:bob" "<bob-demo-password>" --project src\LibraryBooking.Api
dotnet user-secrets set "Demo:Passwords:carol" "<carol-demo-password>" --project src\LibraryBooking.Api
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet run --project src\LibraryBooking.Api -- --urls http://localhost:5080
```

In another terminal:

```powershell
npm --prefix web run dev
```

Open the Vite URL printed in that terminal. The development server proxies `/api`
to `http://localhost:5080`; use the frontend URL for sign-in, not the API port.
Sign in as `alice@demo.local` (Community) or `admin@demo.local` (Admin) with the
password you configured. Set `Demo:ShowCredentials=true` only for an intentionally
public demo: it exposes the configured demo logins on the sign-in page.

The app uses **demo credit only**, never real payments. Each account starts with
USD 1,000. Negative balances are allowed. Booking times are always entered and
displayed in the library's snapshotted IANA zone, not the viewer's time zone.
Returns are automatic at appointment end.

## Common commands

| Alias | Command |
|---|---|
| B | `dotnet build LibraryBooking.slnx -c Release` |
| TD | `dotnet test tests\LibraryBooking.Domain.Tests` |
| TI | `dotnet test tests\LibraryBooking.Api.IntegrationTests` |
| TW | `npm --prefix web run lint; npm --prefix web run test -- --run; npm --prefix web run build` |
| TE | `npm --prefix e2e test` |

Browser smoke tests require the admin test connection in the process environment,
plus `npm --prefix e2e ci` and
`npm --prefix e2e run install-browser`. They create their own disposable database,
generate demo passwords, and start/stop isolated API and Vite processes. See
[testing](docs/testing.md) for the scenarios and test-clock restrictions.

## Container deployment

Docker is optional for local development. With Docker Engine and Compose installed:

```powershell
Copy-Item deploy\.env.example deploy\.env
# Fill the five password values in deploy\.env using your editor.
docker compose --env-file deploy\.env -f deploy\docker-compose.yml up --build -d
docker compose --env-file deploy\.env -f deploy\docker-compose.yml ps
```

Open `http://localhost:8080`. PostgreSQL has a persistent named volume and is not
published to the host. The unprivileged Nginx frontend serves SPA deep links and
proxies the API on the same origin. `/health` checks the API's real database
connection. Startup migrations and idempotent demo seeding run before API readiness.
Initial startup/build can take a few minutes; check Compose logs if health is not ready.

```powershell
docker compose --env-file deploy\.env -f deploy\docker-compose.yml logs --tail 100 api web
docker compose --env-file deploy\.env -f deploy\docker-compose.yml down
```

`down` preserves the database volume. Do not use `down --volumes` unless you intend
to erase the entire demo database. Changing PostgreSQL's password environment value
does not rotate an existing volume's database password.

The supplied Compose file is a **loopback-only HTTP demo**, with secure cookies
disabled solely for localhost HTTP. Before public hosting, terminate TLS, set
`Auth__CookieSecure=Always`, disable exposed demo credentials, configure trusted
proxy/host handling for your provider, persist ASP.NET Data Protection keys across
replicas/restarts, back up PostgreSQL, and manage secrets outside source control.
Do not expose the database port or Testing-only clock controls publicly.
No hosting provider or public deployment is configured.

## Documentation

- [Domain engine](docs/domain.md)
- [Backend](docs/backend.md)
- [Frontend](docs/frontend.md)
- [Testing](docs/testing.md)
