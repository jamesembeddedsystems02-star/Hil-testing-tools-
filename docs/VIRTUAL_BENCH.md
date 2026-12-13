# Virtual bench quick reference
Install the .NET 10 SDK on Windows and run:
```powershell
dotnet run --project src/Hil.Desktop/Hil.Desktop.csproj
dotnet run --project tests/Hil.SmokeTests/Hil.SmokeTests.csproj -- results.csv
```
The workbench provides six dSPACE-style tools on one virtual platform (see INTEGRATED_WORKSPACES.md), 8 built-in scenarios, 10 built-in test sequences and 48 automated regression tests. No physical I/O is implemented. The educational ACC/AEB model is not production ECU logic, and the 20 ms virtual step is not a real-time scheduling guarantee. Next milestones are listed in DSPACE_GAP_REVIEW.md.
