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

Projects are added in later milestones; the solution (`LibraryBooking.slnx`) starts empty.

## Prerequisites

- .NET SDK 10.0.x (pinned in `global.json`, `rollForward: latestFeature`)
- Node.js 24+
- PostgreSQL 17 on `localhost:5432`

## Setup

```powershell
dotnet tool restore                          # installs dotnet-ef from .config\dotnet-tools.json
dotnet build LibraryBooking.slnx -c Release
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

## Common commands

| Alias | Command |
|---|---|
| B | `dotnet build LibraryBooking.slnx -c Release` |
| TD | `dotnet test tests\LibraryBooking.Domain.Tests` |
| TI | `dotnet test tests\LibraryBooking.Api.IntegrationTests` |
| TW | `npm --prefix web run lint; npm --prefix web run test -- --run; npm --prefix web run build` |
| TE | `npm --prefix e2e test` |

## Documentation

- [Domain engine](docs/domain.md)
- [Backend](docs/backend.md)
- [Frontend](docs/frontend.md)
- [Testing](docs/testing.md)
