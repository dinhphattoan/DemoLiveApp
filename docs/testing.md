# Testing

The domain project has pure xUnit tests for result values, persistence-facing
contracts, and structural scheduling validation. Run them from the repository
root:

```powershell
dotnet test tests\LibraryBooking.Domain.Tests -c Release
```

Build all projects in the solution with:

```powershell
dotnet build LibraryBooking.slnx -c Release
```

The repository's later integration, web, and end-to-end test suites are added
by their respective milestones.
