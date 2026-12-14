# Gap review against the dSPACE toolchain

Independent learning project. dSPACE product names are used only to describe the workflow each workspace imitates; no dSPACE code, assets, file formats or affiliation.
Reference: dSPACE product pages for ControlDesk, ConfigurationDesk/Bus Manager, AutomationDesk and ModelDesk (dspace.com), plus general knowledge of the tools.

Evidence for recorder triggers, playback, and virtual CAN FD is maintained in the [implementation evidence table](SOFTWARE_PARITY_ACCEPTANCE.md#implementation-evidence).

Status legend: **Done** = implemented and covered by automated tests or the Windows UI smoke test · **Partial** · **Gap** = not implemented.

## 1. Toolchain flow

| dSPACE flow step | Real tool | Before this branch | Now |
|---|---|---|---|
| Connect model ports to I/O functions and external devices, resolve conflicts, build the real-time application | ConfigurationDesk | Three fixed boxes | **Done** — editable signal chain, conflicts viewer, build (blocked by errors), application loaded on the platform |
| Import communication matrix, configure restbus, map bus signals to the model | Bus Manager | Read-only list of 4 values | **Done** — DBC import, ECU/frame/signal browser, restbus at GenMsgCycleTime, signal mapping, RX timeout substitution |
| Parameterize model, define maneuvers and traffic, download to the simulator | ModelDesk | Lead-speed slider and radar checkbox | **Done** — parameter set, maneuver segments, traffic fellows, fault events, preview, download |
| Go online, build layouts from the variable browser, calibrate, record | ControlDesk | Fixed readouts and two small plots | **Done** — Project Manager, Variable Browser, free-form layout with 6 instrument types, working/reference page, data sets, recorder to MF4/CSV, Measurement Data Pool |
| Visualise the running simulation | MotionDesk | Visual-only scene; demos invisible to the ADAS model | **Done** — scenario traffic rendered from the model; radar, AEB and collision react to it |
| Automate tests through the XIL API, produce reports | AutomationDesk | Fixed regression list | **Done** — sequences built from library blocks, offline execution, verdicts, result browser, HTML report, JSON import/export |
| One project holding everything | dSPACE projects/experiments | None | **Done** — `.gshil` project file (configuration, bus, scenarios, sequences, layout, calibration) |

## 2. Interface

| dSPACE UI element | Now |
|---|---|
| Ribbon with File tab and task tabs | **Done** in every workspace (File · Home · tool-specific tabs) |
| Quick access toolbar | **Done** (new/open/save, run/stop/reset) |
| Project Manager / navigator pane | **Done** (Configuration, Measurement, Automation, Scenario, Bus) |
| Properties pane | **Done** (Configuration properties browser, instrument properties, block properties, signal properties) |
| Message Viewer | **Done** (bottom of the window) |
| Free placement of instruments on a layout | **Done** (drag on a 10 px grid; positions saved in the project) |
| Separate application windows per tool | **Done** — every tool can be opened in its own window (quick access ⧉ or right-click its tab) and docks back when closed |
| Multiple layouts per experiment | **Done** — layout document tabs; new/rename/delete |
| Floating/dockable panes inside a tool | **Partial (PR #4)** — shared pane headers now support Float and automatic Dock Back on close, with live content and state preserved; drag-to-origin (PR #4), persistent visibility and floating bounds are available; docking to arbitrary pane groups, edge docking zones and auto-hide remain gaps |
| Instrument property editing | **Partial** — title and fixed Y axis; no colours or line styles |

## 3. Remaining functional gaps (for later milestones)

| Area | Gap |
|---|---|
| ControlDesk | Multi-stage trigger chains, XY/index plotters, multiple rasters per platform, ECU calibration via XCP/A2L, embedded Python interpreter |
| ConfigurationDesk | Simulink/FMU model analysis, multi-core/task configuration, real code generation (the build produces a description only) |
| Bus Manager | ARXML/LDF/FIBEX, extended/nested multiplexed signals, E2E/checksum and counter configuration, bus-trace replay |
| AutomationDesk | Parallel block, data objects, STZ signal descriptions, PDF reports, test management integration (If/Else, Loop and Ramp stimulus are done) |
| ModelDesk | Road generator (curves, lanes), conditions/triggers between maneuver steps, parameter variation |
| MotionDesk | Saving animations to file, multiple observers side by side, sensor visualisation beyond the illustrative radar cone |
| Platform | Hard real time, physical I/O and electrical fault insertion remain out of scope (see HARDWARE_ROADMAP.md) |

## 4. Model limitations made visible

- Collision is now detected and latched (`Simulation/Collision`, impact speed). The original model let the gap stay at zero silently.
- With TTC 1.5 s and −6 m/s² the AEB can only avoid stationary targets below about 65 km/h closing speed; `TC_AEB_Limit_100kph` documents this.
- Radar loss still commands zero acceleration with no warning (original behaviour kept; FI-001 unchanged).

## 5. Validation

- The [regression test catalog](TEST_CATALOG.md#complete-model-and-toolchain-results) explains how to run the model/toolchain suite. For the exact test list and outcomes on a commit, use `results.csv` from that commit's `virtual-test-results` [CI artifact](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/actions/workflows/ci.yml).
- MF4 output checked with asammdf (version 4.10, units, timestamps, values match the CSV export).
- Windows GUI smoke test (`tests/Hil.UiSmoke`) opens the real application on GitHub Actions, runs every workspace's self-check (build, calibration, recording, scenario download, sequence execution, bus manipulation and timeout) and fails on exceptions or WPF binding errors. Screenshots are uploaded as the `ui-screenshots` artifact.

## Updated learning scope

See [the 14-gap learning roadmap](HIL_LEARNING_LAB_ROADMAP.md) for the Build 43 baseline audit and current closure criteria. The timing learning lab teaches simulated deadline and blocking analysis; actual independent model/recorder/bus execution is still outstanding (#30).
