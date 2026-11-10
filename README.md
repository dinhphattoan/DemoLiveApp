# Library Booking System

A library booking demo built with ASP.NET Core (.NET 10), EF Core, Identity,
PostgreSQL 17, React, TypeScript, Vite and MUI. It uses demo credits, not real
payments. The source specification is [Plan.md](Plan.md); final behavior includes
automatic returns and splitting charged occurrences into fixed bookings on edit.

## Repository layout

| Path | Contents |
|---|---|
| `src\LibraryBooking.Domain` | Pure scheduling, clash, pricing and lifecycle engine |
| `src\LibraryBooking.Infrastructure` | EF Core, Identity, repositories and seed data |
| `src\LibraryBooking.Api` | Controllers, application services and background settlement |
| `tests\` | Domain, persistence and real-PostgreSQL integration tests |
| `web\` | React frontend |
| `e2e\` | Playwright browser smoke tests |
| `deploy\` | Dockerfiles, same-origin proxy and Compose |

## Prerequisites

- .NET SDK 10.0.x, as configured in `global.json`
- Node.js 24+
- PostgreSQL 17

## Local setup

Run from the repository root:

```powershell
dotnet tool restore
dotnet build LibraryBooking.slnx -c Release
npm --prefix web ci
```

Create an empty `librarybooking` database using your PostgreSQL administration
tool. Supply the connection through API user-secrets, never a tracked file.
Replace every password placeholder below locally before running the commands.

```powershell
dotnet user-secrets set 'ConnectionStrings:Default' 'Host=127.0.0.1;Port=5432;Database=librarybooking;Username=postgres;Password=<your-database-password>' --project src\LibraryBooking.Api
dotnet user-secrets set 'Database:MigrateOnStartup' 'true' --project src\LibraryBooking.Api
dotnet user-secrets set 'Seed:Reference' 'true' --project src\LibraryBooking.Api
dotnet user-secrets set 'Seed:Demo' 'true' --project src\LibraryBooking.Api
dotnet user-secrets set 'Seed:Bookings' 'true' --project src\LibraryBooking.Api
dotnet user-secrets set 'Auth:CookieSecure' 'None' --project src\LibraryBooking.Api
dotnet user-secrets set 'Demo:Passwords:admin' '<admin-demo-password>' --project src\LibraryBooking.Api
dotnet user-secrets set 'Demo:Passwords:alice' '<alice-demo-password>' --project src\LibraryBooking.Api
dotnet user-secrets set 'Demo:Passwords:bob' '<bob-demo-password>' --project src\LibraryBooking.Api
dotnet user-secrets set 'Demo:Passwords:carol' '<carol-demo-password>' --project src\LibraryBooking.Api
dotnet run --project src\LibraryBooking.Api
```

Demo passwords require uppercase, lowercase, a digit, punctuation and at least six
characters. Do not reuse your database password. Saving a secret does not validate
its password; Identity validates demo passwords during account initialization.

The `http` launch profile selects Development and port 5080, so `dotnet run`
loads API user-secrets automatically. Published applications do not use launch
profiles and need their own environment configuration.

In another terminal:

```powershell
npm --prefix web run dev
```

Open the frontend URL printed by Vite. Its `/api` proxy targets
`http://localhost:5080`; use the frontend URL to sign in.

| Role | Email | Password |
|---|---|---|
| Admin | `admin@demo.local` | Your configured admin demo password |
| Community | `alice@demo.local` | Your configured Alice demo password |
| Community | `bob@demo.local` | Your configured Bob demo password |
| Community | `carol@demo.local` | Your configured Carol demo password |

`Demo:ShowCredentials=true` intentionally exposes demo logins on the sign-in page;
enable it only for disposable demonstration accounts. Each account starts with
USD 1,000 in demo credit. Negative balances are allowed. Appointment dates and
times use the library's snapshotted IANA zone, never the viewer's time zone.
Returns are automatic at appointment end.

## Validation

```powershell
dotnet build LibraryBooking.slnx -c Release
dotnet test tests\LibraryBooking.Domain.Tests -c Release
dotnet test tests\LibraryBooking.Infrastructure.Tests -c Release
npm --prefix web run lint
npm --prefix web run test -- --run
npm --prefix web run build
```

Real-PostgreSQL integration tests require a maintenance connection with permission
to create databases. Configure it outside the repository:

```powershell
dotnet user-secrets set 'ConnectionStrings:TestAdmin' 'Host=127.0.0.1;Port=5432;Database=postgres;Username=postgres;Password=<your-database-password>' --project tests\LibraryBooking.Api.IntegrationTests
dotnet test tests\LibraryBooking.Api.IntegrationTests -c Release
```

Browser smoke tests require `ConnectionStrings__TestAdmin` in the process
environment. They generate disposable demo credentials and start isolated API,
Vite and database instances:

```powershell
npm --prefix e2e ci
npm --prefix e2e run install-browser
npm --prefix e2e run typecheck
npm --prefix e2e test
```

See [the E2E guide](e2e/README.md) for configuration and cleanup behavior.

## Container deployment

With Docker Engine and Compose installed:

```powershell
Copy-Item deploy\.env.example deploy\.env
# Fill the five password values in deploy\.env using your editor.
docker compose --env-file deploy\.env -f deploy\docker-compose.yml up --build -d
docker compose --env-file deploy\.env -f deploy\docker-compose.yml ps
```

Open `http://localhost:8080`. PostgreSQL has a persistent named volume and no
published database port. Unprivileged Nginx serves SPA deep links and proxies the
API on the same origin. `/health` checks the API's actual database connection.
Startup migrations and idempotent demo seeding run before API readiness.

```powershell
docker compose --env-file deploy\.env -f deploy\docker-compose.yml logs --tail 100 api web
docker compose --env-file deploy\.env -f deploy\docker-compose.yml down
```

`down` preserves data. Do not use `down --volumes` unless you intend to erase the
demo database. Changing PostgreSQL's environment password does not rotate the
password in an existing database volume.

The supplied Compose file is a **loopback-only HTTP demo**; secure cookies are
disabled solely for localhost HTTP. Before public hosting, terminate TLS, set
`Auth__CookieSecure=Always`, disable exposed demo credentials unless deliberately
public, configure trusted proxies/hosts, persist ASP.NET Data Protection keys,
back up PostgreSQL and manage secrets outside source control. Never expose
Testing-only clock controls publicly. No public hosting provider is configured.

CI is configured to build/test the backend and frontend, run browser smoke tests,
and build the containers. Docker execution and remote CI still need validation
on an environment where those services are available.

## Documentation

- [Domain engine](docs/domain.md)
- [Backend](docs/backend.md)
- [Frontend](docs/frontend.md)
- [Testing](docs/testing.md)
