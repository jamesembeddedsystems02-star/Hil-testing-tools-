# Virtual bench quick reference
Install the .NET 10 SDK on Windows and run:
```powershell
dotnet run --project src/Hil.Desktop/Hil.Desktop.csproj
dotnet run --project tests/Hil.SmokeTests/Hil.SmokeTests.csproj -- results.csv
```
The workbench provides dSPACE-style tools on one virtual platform (see [Integrated workspaces](INTEGRATED_WORKSPACES.md)), with built-in scenarios and automation sequences. Open Scenario to see the current examples and use the [test catalog](TEST_CATALOG.md) to generate the complete regression CSV. No physical I/O is implemented. The educational ACC/AEB model is not production ECU logic, and the 20 ms virtual step is not a real-time scheduling guarantee. Next milestones are listed in DSPACE_GAP_REVIEW.md.
