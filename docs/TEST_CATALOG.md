# Virtual regression test catalog

These tests validate only the simplified in-process model. They do not establish ISO 26262 compliance, OEM requirements coverage, sensor performance or hardware readiness.

| ID | Setup and action | Implemented pass condition |
|---|---|---|
| SIM-001 | Default model; run 500 steps | Virtual time equals 10 s within 1e-8 s |
| ACC-001 | Default model; run 500 steps | Ego speed below 22.22 m/s and gap positive |
| AEB-001 | Reset to ego 20 m/s, lead 0 m/s, gap 10 m, set speed 20 m/s; run one step | Mode AEB demo and acceleration exactly -6 m/s² |
| FI-001 | Default model; step once, invalidate radar, step again | Radar invalid, acceleration zero, mode Radar unavailable |
| FI-002 | Default model; invalidate radar and step, restore radar and step | Radar valid and mode ACC |
| CFG-001 | Reset with gap -1 m | ArgumentOutOfRangeException thrown |
| SIM-002 | Step from defaults, reset, step again | First and second Sample records equal |

## Execution and evidence
```powershell
dotnet run --project tests/Hil.SmokeTests/Hil.SmokeTests.csproj -c Release -- results.csv
```

CSV fields: id, name, result, evidence. A result is PASS or FAIL. Exceptions within individual tests are captured as failed evidence. GitHub Actions runs the console test and attempts to upload the CSV artifact even if the test step fails.

## Example expected CSV (illustrative, not a measured report)
```csv
id,name,result,evidence
"SIM-001","Fixed virtual time",PASS,"time=10.000000 s"
```
Numeric formatting can depend on the runtime culture. Inspect actual results instead of treating this sample as a test record.

## Missing coverage
Boundary and non-finite inputs across each parameter, long-duration behavior, virtual time versus wall time, collision and sensor model validity, UI command and binding tests, CAN communication and diagnostic timeout/recovery, hardware safe states, scheduler jitter and end-to-end latency. Add separate requirements and test IDs when those functions are implemented.
