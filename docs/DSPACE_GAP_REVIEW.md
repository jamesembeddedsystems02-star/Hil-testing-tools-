# Gap review against the dSPACE toolchain

Build 52 baseline and Build 53 candidate scope (2026-12-18). Independent virtual training workbench; not dSPACE software, not hardware-certified, and not a vendor API/file-format implementation. "Implemented" means a usable **virtual** workflow, not full feature parity. Check the exact main commit's CI evidence for validation.

Official workflow references: [ConfigurationDesk](https://www.dspace.com/en/pub/home/products/sw/impsw/configurationdesk.cfm), [SCALEXIO](https://www.dspace.com/en/pub/home/products/hw/simulator_hardware/scalexio.cfm), [ControlDesk and Bus Navigator](https://www.dspace.com/en/pub/home/products/sw/experimentandvisualization/controldesk.cfm), [AutomationDesk](https://www.dspace.com/en/ltd/home/products/sw/test_automation_software/automationdesk.cfm), [ModelDesk](https://www.dspace.com/en/pub/home/products/sw/automotive_simulation_models/produkte_asm/modeldesk.cfm), [historical ASM/MotionDesk ADAS workflow](https://www.dspace.com/en/pub/home/news/engineers-insights/blog_inc_adas_1607.cfm). MotionDesk is a legacy comparison (dSPACE states end-of-life December 31, 2024).

## 1. Toolchain flow

| Workspace | Reference workflow | Implemented virtual functionality | Remaining tracked gap |
|---|---|---|---|
| Configuration | Graphical I/O, model/bus mapping, compile/load application | Editable signal chain and topology, conflict validation, virtual application loading, model metadata/observer tasks | #106 full blank topology; #129/#130 model import/generated code; #29 executable FMI; #30 independent task scheduling |
| SCALEXIO platform | Real-time processors, electrical I/O, FIU, ECU connection | Software simulation clock, logical signal routing and fault states; Build 53 candidate adds selectable compiled scalar channels and opt-in virtual KL30/KL15 source, crank/ground loss and synthetic diagnostic evidence; no physical board or electrical current model | #133 rack architecture and electrical simulation; #30 timing; actual hardware out of scope |
| Bus Manager | Configure network matrices and restbus | DBC classic CAN/CAN FD, configured timing, simple multiplex, counters, virtual capture/replay and ASC export; LDF preview | #24 executable ARXML/LIN, #25 receive E2E/CRC/SecOC, #26 synchronized MF4/replay, #83 multiple matrices and remaining send types |
| ControlDesk | Online measurement, calibration, bus monitoring and experiment instruments | Free-form layouts, individual trace styles, XY/index and state instruments, calculated variables, working/reference calibration, recording and Data Pool; Build 52 candidate adds bounded frame monitor in Bus Navigator | #27 A2L import/CDF, #28 XCP/UDS/ODX, #33 trigger chains and remaining instrument/docking features; #144 monitor acceptance |
| AutomationDesk | Graphical sequences, platform-neutral test libraries, evaluation, reports, execution/debug | Native sequences, aliases, loops, time-window evaluation, virtual pin faults, waveform stimulation, HTML/PDF evidence, online/offline execution; Build 52 candidate adds background offline run with modal edit lock, Abort and progress, plus measured AEB template | #32 parallel execution/debugging/standard interfaces, #142 broader reference benchmark, #147 cancellation acceptance; no ASAM XIL conformance or vendor COM integration |
| ModelDesk | Parameter sets, roads and scenario authoring; online/offline download | Editable parameters, road-relative traffic, maneuver/fault windows, gap triggers and parameter sweeps; Build 52 candidate creates AEB reference scenarios | #31 OpenDRIVE/OpenSCENARIO and richer road/maneuver exchange |
| Motion visualization | Legacy MotionDesk scenario visualization | Model-driven 3D vehicle/pedestrian positions, observer selection, in-memory playback | No physical sensor rendering, full road-network exchange or high-fidelity graphics; part of #31/#142 |
| Project workflow | Experiment and project persistence | Native .gshil configuration, scenarios, aliases, bus, calibration, layouts and sequences | Project integration scope #106/#142; not compatible with vendor files |

## 2. Interface

The independent WPF workbench includes project and variable browsers, editable properties, message viewer, layouts, floating panes, separate workspace windows and graphical sequences. Persistent pane visibility and bounds are supported; arbitrary edge docking/auto-hide remain #33.

## 3. Remaining functional gaps (for later milestones)

Issue links are relative to this repository's [open issues](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/issues). Do not duplicate long-running feature tickets. Prioritize test evidence integrity, execution cancellation, and consistent run-time monitoring before hardware integration. Larger components require independent runtime fixtures and, where applicable, licensed-tool or physical bench validation. The AEB template is an educational scenario, not a regulatory qualification or UDS DTC test.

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
