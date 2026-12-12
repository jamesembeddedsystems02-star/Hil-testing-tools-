# Virtual bench training
Install the .NET 10 SDK on Windows. Run:
```powershell
dotnet run --project src/Hil.Desktop/Hil.Desktop.csproj
dotnet run --project tests/Hil.SmokeTests/Hil.SmokeTests.csproj -- results.csv
```
The workbench provides a project explorer, target configuration summary, live speed and distance, virtual radar failure and recovery, seven automated test cases, and CSV results via the console runner.
No physical I/O is implemented. This educational ACC/AEB model is not production ECU logic. The 20 ms virtual step is not a real-time scheduling guarantee. Verify builds and tests before use. Next milestones: graphical signal mapping, persisted configuration, live plots, test sequence editor, virtual CAN, then validated isolated physical interfaces and independent safety mechanisms.
