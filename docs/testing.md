# Testing

The domain project has pure xUnit tests for result values, persistence-facing
contracts, scheduling validation, and rule expansion. The expansion tests read
`tests\fixtures\engine-cases.json`, a shared fixture format intended for the
later Vitest domain port. Run them from the repository root:

```powershell
dotnet test tests\LibraryBooking.Domain.Tests -c Release
```

Build all projects in the solution with:

```powershell
dotnet build LibraryBooking.slnx -c Release
```

The repository's later integration, web, and end-to-end test suites are added
by their respective milestones.
