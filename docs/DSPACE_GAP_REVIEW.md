# Gap review against the dSPACE toolchain

Independent learning project. dSPACE product names are used only to describe the workflow each workspace imitates; no dSPACE code, assets, file formats or affiliation.
Reference: dSPACE product pages for ControlDesk, ConfigurationDesk/Bus Manager, AutomationDesk and ModelDesk (dspace.com), plus general knowledge of the tools.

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
| Separate application windows per tool | **Partial** — one integrated window with application-style tabs |
| Floating/dockable panes, multiple layouts per experiment | **Gap** — resizable splitters only, one layout |
| Instrument property editing (colours, axes, scaling) | **Gap** — automatic scaling only |

## 3. Remaining functional gaps (for later milestones)

| Area | Gap |
|---|---|
| ControlDesk | Triggers and pre-trigger recording, XY/index plotters, multiple rasters per platform, ECU calibration via XCP/A2L, Python interpreter |
| ConfigurationDesk | Simulink/FMU model analysis, multi-core/task configuration, real code generation (the build produces a description only) |
| Bus Manager | ARXML/LDF/FIBEX, CAN FD, multiplexed signals, E2E/checksum and counter configuration, replay |
| AutomationDesk | Control-flow blocks (If/Loop/Parallel), data objects, signal-based stimulus (STZ), PDF reports, test management integration |
| ModelDesk | Road generator (curves, lanes), conditions/triggers between maneuver steps, parameter variation |
| MotionDesk | Recording and offline playback, sensor visualisation beyond the illustrative radar cone |
| Platform | Hard real time, physical I/O and electrical fault insertion remain out of scope (see HARDWARE_ROADMAP.md) |

## 4. Model limitations made visible

- Collision is now detected and latched (`Simulation/Collision`, impact speed). The original model let the gap stay at zero silently.
- With TTC 1.5 s and −6 m/s² the AEB can only avoid stationary targets below about 65 km/h closing speed; `TC_AEB_Limit_100kph` documents this.
- Radar loss still commands zero acceleration with no warning (original behaviour kept; FI-001 unchanged).

## 5. Validation

- 45 automated model/toolchain tests (`dotnet run --project tests/Hil.SmokeTests`), including all built-in automation sequences.
- MF4 output checked with asammdf (version 4.10, units, timestamps, values match the CSV export).
- Windows GUI smoke test (`tests/Hil.UiSmoke`) opens the real application on GitHub Actions, runs every workspace's self-check (build, calibration, recording, scenario download, sequence execution, bus manipulation and timeout) and fails on exceptions or WPF binding errors. Screenshots are uploaded as the `ui-screenshots` artifact.
