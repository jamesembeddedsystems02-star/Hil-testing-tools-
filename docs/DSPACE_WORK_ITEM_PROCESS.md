# dSPACE-style HIL work-item process — Global Scalar

Status: planned process and acceptance criteria; not yet a fully implemented workflow engine. Independent educational software, not an official dSPACE product.

## Stage gates

| ID | Work item | Responsible workspace | Inputs | Output / handoff | Exit criterion |
|---|---|---|---|---|---|
| WI-01 | Define ECU under test and requirements | Project Manager | ECU functions, signal list, test objectives | `requirements.json` | Every requirement has unique ID and measurable expected behavior |
| WI-02 | Define ECU I/O and communication | ConfigurationDesk + Bus Manager | Pin list, DBC, optional ARXML | signal catalog, bus database, mapping proposal | Units, directions, ranges and CAN IDs validated |
| WI-03 | Build plant/vehicle/environment model | ModelDesk | Vehicle parameters, road/traffic scenario | versioned scenario and parameter set | Reproducible deterministic simulation |
| WI-04 | Configure virtual HIL platform | ConfigurationDesk | Model ports, virtual I/O, bus mapping | `.gshil` configuration snapshot | No unmapped mandatory port or conflicting ownership |
| WI-05 | Configure restbus and fault channels | Bus Manager | DBC, message periods, substitutions | virtual CAN schedules and fault profiles | Decode/encode, periodicity and timeout tests pass |
| WI-06 | Build and deploy virtual application | ConfigurationDesk + Platform | validated project | virtual application manifest with config hash | Build errors block deployment; reset initializes deterministic state |
| WI-07 | Prepare measurement and calibration | ControlDesk | deployed signal registry, requirements | instrument layouts, recorder channels and triggers | Live read/write permissions, units and recorder raster verified |
| WI-08 | Execute manual baseline test | ControlDesk + MotionDesk | baseline scenario | measurement recording and event trace | Expected ACC/AEB baseline passes without injected faults |
| WI-09 | Execute fault-injection campaign | ModelDesk + Bus Manager + AutomationDesk | fault matrix, timing and safe limits | fault traces, observed ECU state and diagnostics | Each fault has injection time, detection time, recovery and verdict |
| WI-10 | Run automated regression | AutomationDesk | test sequences, expected signals and limits | test results, logs, MF4/CSV and HTML report | Pass/fail verdict and reproducible test evidence |
| WI-11 | Review, release and archive | Project Manager | reports, build SHA, config hash, trace | release manifest and archived test evidence | No unexplained failed tests, artifact provenance complete |

## Dependency rules

- WI-01 -> WI-02 and WI-03; WI-02 + WI-03 -> WI-04; WI-04 -> WI-05 -> WI-06.
- WI-06 -> WI-07 -> WI-08 -> WI-09 -> WI-10 -> WI-11.
- If a mapping, model or DBC changes after WI-06, mark deployment, measurements and downstream results **stale** until rebuild and rerun.
- Every work item has `id`, `owner`, `status` (todo/in-progress/blocked/review/done), `dependencies`, `inputs`, `outputs`, `acceptance`, `evidence`, `revision`.
- Do not permit `done` when acceptance evidence is missing. An error in one stage must be visible in the global Project Manager.

## End-to-end reference use case: ACC radar loss

1. WI-01: requirement `ACC-RAD-001` states expected behavior on radar message loss; distinguish current illustrative behavior from desired ECU requirement.
2. WI-02: import DBC; map radar-valid signal to `ACC/RadarValidIn`.
3. WI-03: load lead vehicle braking scenario.
4. WI-04: validate mapping, units and direction.
5. WI-05: configure radar frame period and timeout substitution.
6. WI-06: build and deploy virtual application.
7. WI-07: record virtual time, gap, radar-valid, ACC mode and bus frames.
8. WI-08: verify healthy-radar baseline.
9. WI-09: suppress radar message at configured virtual time.
10. WI-10: assert detection latency, mode transition and recovery; export result and measurement.
11. WI-11: archive configuration, seed, commit SHA and evidence.

## Interface optimization backlog

- **Project Manager**: Work Items tab, dependency graph, status, owner, evidence links, blocking diagnostics, artifact revisions.
- **ConfigurationDesk**: contextual `Validate`, `Build`, `Deploy`; prohibit deployment on unresolved mandatory mappings.
- **Bus Manager**: `Import`, `Map`, `Simulate`, `Inject`, `Monitor`; show canonical paths and message timestamps.
- **ModelDesk**: scenario editor, preview, versioned parameter sets, download.
- **ControlDesk**: online/offline state, layouts, calibration, recorder and export.
- **AutomationDesk**: requirement-to-test linkage, sequence execution, verdicts, reports and evidence.
- **MotionDesk**: read-only synchronized visualization, deterministic replay.
- **Global status bar**: project revision, configuration hash, deployed hash, simulation clock, dirty/stale state, last verdict.

## Implementation slices and test gates

**Slice A — work-item domain model**: serializable work-item records, dependency validation, cycle detection, status transitions, invalid/missing evidence rejection, project persistence. Tests: WI-T01..WI-T06.

**Slice B — project dashboard**: list, filtering, details, edit, drag/reorder only where dependencies allow, diagnostics, evidence links, stale propagation. UI smoke: WI-U01..WI-U05.

**Slice C — cross-tool navigation**: launch the correct workspace from a work item, validate stage completion against actual configuration/test artifacts. Tests: WI-X01..WI-X06.

**Slice D — full ACC demonstration**: run the eleven-stage workflow, save/reopen, inject radar loss, export MF4/CSV/HTML and verify provenance. Tests: WI-E01..WI-E05.

These are planned tests, not passing test results. Do not merge or release until implemented and verified by Windows CI and UI smoke.
