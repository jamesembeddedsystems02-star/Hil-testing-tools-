# Regression test catalog

These tests validate the simplified in-process model and the toolchain layer around it. They do not establish ISO 26262 compliance, OEM requirements coverage, sensor performance or hardware readiness.

## Complete model and toolchain results

Run on any OS with the .NET 10 SDK:

```powershell
dotnet run --project tests/Hil.SmokeTests/Hil.SmokeTests.csproj -c Release -- results.csv
```

Exit code 0 means every test passed. CSV fields: id, name, result (PASS/FAIL), evidence. Exceptions inside a test are captured as failed evidence. For a GitHub run, open [Build and virtual tests](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/actions/workflows/ci.yml), select the run for the exact commit, and download `virtual-test-results` → `results.csv`. The generated CSV is authoritative for the case list, count and verdicts for that commit.

## Curated examples

This illustrative subset helps readers learn what to look for in a CSV. The example evidence is historical, not a claim about the latest run.

| ID | Test | Example evidence |
|---|---|---|
| SIM-001 | Fixed virtual time | time=10.000000 s |
| ACC-001 | Following response | speed=13.919 m/s; gap=23.883 m |
| AEB-001 | Toy model TTC threshold | mode=AEB demo; accel=-6 m/s^2 |
| FI-001 | Radar loss fallback | Radar unavailable |
| FI-002 | Radar recovery | ACC |
| CFG-001 | Reject invalid scenario | Invalid gap rejected |
| SIM-002 | Repeatable reset | First sample equality after reset |
| MOT-001 | Ego travel integration | travel=0.443800 m; expected=0.443800 m |
| MOT-002 | Travel reset and repeatability | travel=38.679605 m; reset=True |
| MOT-003 | Gap changes consistently with travel | gap=39.834000 m; expected=39.834000 m |
| MOT-004 | Timed pedestrian crossing | before=(-4, -25); middle=(0, -25); after=(4, -25) |
| MOT-005 | Signal and trajectory composition | pose=(0, -30.4) |
| MOT-006 | Trajectory reset and invalid input | Reset pose restored; invalid duration rejected |
| PAR-001 | Reference calibration equals original model; invalid parameter rejected | defaults match; AebTtc=-1 rejected |
| COL-001 | Collision detected and latched (100 km/h, stopped vehicle) | collision=True; impact=34.56 km/h; with=Lead vehicle |
| COL-002 | Stop without contact from 50 km/h | speed=0.025 m/s; gap=3.045 m |
| TRF-001 | Pedestrian crossing triggers AEB without contact | AEB=True on 'Pedestrian'; collision=False |
| TRF-002 | Object outside the ego path is ignored by the radar | target=Lead vehicle; mode=ACC |
| SCN-001 | Lead maneuver ramps at the configured deceleration | lead 100.008 → 85.608 km/h in 1 s |
| SCN-002 | All built-in scenarios survive JSON round trip and validation | Built-in scenarios deserialize and validate |
| SCN-003 | Invalid scenario rejected | negative accel rejected |
| VAR-001 | Variable access: calibration write, read-only and range protection | 28 variables; write=True; readOnly=True; range=True |
| REC-001 | Recorder raster and CSV export | samples=11; channels=8 |
| REC-002 | Recorder start trigger with pre-trigger and automatic stop | trigger at 1.74 s; recorded 0.72 … 3.74 s (152 samples) |
| MDF-001 | MF4 export structure (ID, HD, DG/CG/CN, DT size) | 10096 bytes; DT=7296 (expected 7296) |
| DBC-001 | Sample DBC parses messages, signals and cycle times | messages=3; signals=9; cycles=20/20/100 |
| CAN-001 | Intel and Motorola bit layout | intel=34 12; motorola=12 34 |
| CAN-002 | Signed scaling round trip and saturation | relSpeed=-12.34; distance saturated=655.35 |
| RBS-001 | Restbus transmits at GenMsgCycleTime | RDR_Object=50; ACC_Status=10 |
| RBS-002 | Radar message loss: COM timeout substitutes invalid, then recovers | invalid at 5.08 s; valid again at 8.02 s |
| RBS-003 | Bus manipulation of RDR_ObjValid reaches the ACC | forced: Radar unavailable; released: ACC |
| ASC-001 | Trace exports in Vector ASC format | 0.000000 1  300             Tx   d 8 A0 0F 41 03 01 00 00 00 |
| AUT-TC_ACC_Following | Built-in sequence: ACC settles behind a slower lead vehicle without contact. | 7 blocks; 25 s virtual |
| AUT-TC_ACC_LeadBraking | Built-in sequence: Lead brakes to 30 km/h at 4 m/s² and recovers; no contact, gap stays above 5 m. | 4 blocks; 30 s virtual |
| AUT-TC_AEB_StoppedVehicle_50kph | Built-in sequence: AEB/ACC stop before a stationary vehicle from 50 km/h. | 5 blocks; 14.82 s virtual |
| AUT-TC_AEB_Limit_100kph | Built-in sequence: Documents the AEB design limit: a collision is expected from 100 km/h (closing speed above ~65 km/h). | 4 blocks; 3.98 s virtual |
| AUT-TC_FI_RadarDropout | Built-in sequence: Radar invalid 5–8 s: controller degrades to zero request and recovers afterwards. | 6 blocks; 8.02 s virtual |
| AUT-TC_BUS_RadarTimeout | Built-in sequence: RDR_Object not sent 5–8 s: COM timeout (60 ms) substitutes invalid; recovers when frames return. | 6 blocks; 8.1 s virtual |
| AUT-TC_AEB_Pedestrian | Built-in sequence: AEB brakes for a crossing pedestrian; no contact. | 4 blocks; 10.06 s virtual |
| AUT-TC_ACC_CutIn | Built-in sequence: A slower car cuts in 25 m ahead; ACC/AEB adapt without contact. | 4 blocks; 20 s virtual |
| AUT-TC_ACC_LeadSpeedSweep | Built-in sequence: Stimulus loop: the lead speed ramps 30 ↔ 70 km/h three times; ACC must never touch the lead. | 17 blocks; 72 s virtual |
| AUT-TC_CAL_TimeGap | Built-in sequence: Calibration: a larger time gap gives a larger steady-state gap. | 5 blocks; 40 s virtual |
| AUT-002 | Failed checks and errors are reported, not hidden | fail=Failed; error=Error after 1 block |
| AUT-003 | Sequence JSON round trip and HTML report | 10 sequences; report 17306 chars |
| AUT-004 | Control flow: If/Else branches, Loop count, Ramp stimulus, structure errors | verdict=Passed; t=5 s; then-branch=True; errors: 'Else without a matching If.', 'Loop is not closed by End loop.' |
| CFG-002 | Default signal chain has no conflicts and builds | 1 info; ACC_VirtualBench.rta |
| CFG-003 | Conflicts block the build (resource clash, direction mismatch) | 2 errors |
| PRJ-001 | Project file round trip and apply to platform | 25673 chars; scenario=Cut-in |

Groups: SIM/ACC/AEB/FI/CFG-001/MOT — original model tests (unchanged). PAR calibration · COL collision · TRF traffic · SCN scenarios · VAR variable access · REC/MDF recorder, trigger and MF4 · DBC/CAN/RBS/ASC bus · AUT automation sequences and control flow · CFG-002/003 signal chain · PRJ project file.

## Practical ECU test recipes

[Practical HIL labs](PRACTICAL_HIL_LABS.md) documents six executable learner cases. The `PRACTICAL-LAB_*` regressions cover project roundtrip, offline and shared virtual execution, measured capture/report and a deliberately wrong expected value that must fail. Windows GUI smoke exercises repeated creation and execution. These supplement, not replace, the existing ADAS samples and separate safety acceptance.

## Windows GUI smoke test

```powershell
dotnet run --project tests/Hil.UiSmoke/Hil.UiSmoke.csproj -c Release -- screenshots
```

Opens the real workbench window, runs the platform for 4 s, then visits every workspace and runs its self-check:

| Workspace | Self-check |
|---|---|
| Configuration | Build the default application; inject a resource conflict and confirm it is reported; restore |
| Measurement | New layout with a fixed-axis Time Plotter, calibrate TimeGap, triggered recording (gap < 30 m, 1 s pre-trigger, 2 s duration), MF4 export, recording viewer with cursor |
| Automation | Execute all sequences (all must pass); build a failing sequence and confirm it fails; build a Loop + Ramp sequence through the UI and check its duration; write the HTML report |
| Scenario | Download 'Pedestrian crossing' and run it; reject an invalid gap; restore the default scenario |
| Motion | Load the crossing scenario, confirm the model object is rendered and AEB is active; record 3 s of animation and play a frame back |
| Bus Manager | Force RDR_ObjValid = 0 (ACC loses radar), switch RDR_Object off (timeout detected), apply mappings, export ASC; use a separate DBC and overrides to verify the active multiplexed signal in Properties |

Finally it opens Measurement in its own window, screenshots it, closes it and confirms the tool docks back. The test fails on any exception, on a WPF data-binding error, or if the simulation does not advance. It saves one PNG per workspace (CI artifact `ui-screenshots`).

`TC-BUS-08` checks simple single-selector DBC multiplexing with independent cantools raw payload vectors. Follow-on cases cover timeouts and inactive/unknown branches, unsupported definitions and compatible DBC replacements.

## Not covered

Hardware I/O (including physical CAN FD and its timing), real-time timing and jitter, ARXML and extended/nested multiplexed signals, pixel-level visual regression, user interaction timing (drag and drop, typing). Manual GUI checks remain listed in USER_GUIDE.md.
