# dSPACE-focused training parity audit (independent Global Scalar implementation)

**Updated:** 2026-12-13. **Status:** Training reference and feature backlog, not a statement of equivalence or certification.

The goal is to teach concepts, workflow order and interaction patterns that transfer to dSPACE products. The app is independently developed and branded. Do not copy vendor binary resources, artwork, source code, logos or proprietary UI assets. Names are used only to identify the workflow being taught.

Official references:
- [ConfigurationDesk features and signal chain](https://documentation.dspace.com/helpsetid%3DConfigurationDeskGettingStarted%26externalid%3DTopic_2dbb4241-71f7-47e5-9e99-6963dacf3eaf_--_)
- [ControlDesk functionality and optional modules](https://www.dspace.com/en/inc/home/products/sw/experimentandvisualization/controldesk.cfm)
- [AutomationDesk functionality and library architecture](https://www.dspace.com/en/ltd/home/products/sw/test_automation_software/automationdesk.cfm)
- [ConfigurationDesk official introductory learning path](https://www.dspace.com/en/ltd/home/medien/videos/tutorials/configurationdesk_videos.cfm)

## Learner-facing interface parity

| dSPACE concept | Current Global Scalar teaching affordance | Missing before genuine tool familiarization parity | Proof needed |
|---|---|---|---|
| ConfigurationDesk project/application navigator | Project tree, editable signal chain, function properties, conflict/build panels | Full topology/device/function library, task/raster configuration, multiple apps/models, FMU/Simulink, code generator | Create/model/map/validate/build/reload project with conflict cases |
| ConfigurationDesk Bus Manager | DBC import; ECU/message/signal tree; CAN restbus and timeout substitution | LIN/LDF, FlexRay/FIBEX, CAN FD, ARXML, mux, E2E and counters, frame replay | Network matrix import, bus trace, timeout and checksum exercises |
| ControlDesk experiment/project manager | Variable browser, calibration and multiple layouts | Per-experiment platform mapping, operator mode and role handling | Open/close/replace experiment while preserving mappings |
| ControlDesk instrument selector/layouting | Six instruments, drag positioning, properties and layout tabs | Full gauge/XY/index plotters, tab/pane docking groups, instrument-specific rich property editors | Train without needing to redesign exercise |
| ControlDesk measuring/recording | Live variables, trigger/pretrigger/autostop, MF4/CSV, cursor viewer | Trigger chains, multiple rasters, synchronized mixed bus/ECU recording | MF4 signal, unit, raster and trigger assertions |
| ControlDesk ECU calibration/diagnostics | Model parameter calibration only | A2L/XCP, ODX, diagnostic sessions, DID/DTC and flashing simulation | Simulated XCP/UDS protocol scenarios and negative tests |
| ControlDesk Signal Editor / Bus Navigator | Some scenario stimulus and bus monitoring | Graphical stimulus waveforms, STZ, CAN FD/LIN/FlexRay/Ethernet loggers | Repeatable generator/replay exercises |
| AutomationDesk sequence/test project | Library steps, If/Else, loop, ramp, verdicts, HTML report | Signal-based authoring, debugger, data objects, parallel blocks, PDF, test management API, Python | Run/step/inspect report and replay deterministic outcomes |
| ModelDesk vehicle and roads | Traffic, maneuvers, parameter sets, fault events | Curves, lane networks, conditional maneuvers, parameter sweeps | Validate road, traffic and maneuver condition scenarios |
| MotionDesk visualization | Traffic visualization, sensor cone, recording/playback | Multiple observer views, configurable sensors, export movie | Synchronized playback with recorded simulation events |
| Docking and windows | Whole-workspace undock/redock; **PR #4** individual panes Float and Dock Back | Drag-to-dock targets, tabbed docking, auto-hide, persistent tool-window layout | WPF GUI smoke for float/redock, window ownership, resize and restored content |
| VEOS/SCALEXIO platform | Fixed-step software-only virtual model, no physical I/O | Production RT scheduler, real ECUs, FIU, HIL I/O and hardware driver support | Always distinguish virtual from physical HIL in learning materials |

**Interpretation:** Current implementation is an educational virtual bench, **not** equivalent to the complete dSPACE suite. A green CI build cannot establish fidelity of a vendor workflow without independent, version-specific manual comparison.

## Required learner journey

1. **Configuration lesson:** create a project, add external ECU ports, inspect a signal chain, deliberately create a mapping conflict, resolve it, validate, build, and deploy to the virtual platform.
2. **Bus lesson:** import the supplied DBC, locate radar object validity and distance signals, map to model variables, run the restbus and inspect RX timeout substitution.
3. **Model lesson:** choose 'Lead vehicle brakes' then 'Pedestrian crossing'; edit parameter and maneuver profile; download a scenario and observe it start from a reset state.
4. **ControlDesk lesson:** browse variables, create a layout with numerical and plot instruments, set calibration values, compare working/reference pages, configure a recording trigger, export MF4 and inspect it with the cursor.
5. **Automation lesson:** assemble reusable steps to set stimulus and assert ACC/AEB states, run the baseline and fault cases, inspect verdicts, export HTML evidence.
6. **MotionDesk lesson:** display the same scenario's ego/traffic states and review recorded playback without modifying live test state.
7. **Workspace lesson:** float a Project Manager or Properties pane, manipulate the active tool, close the floating pane to restore it; separately undock the entire tool into its own window and return it.

## Release acceptance beyond green tests

- Verify every ribbon action and context-menu item actually performs a task; no empty or misleading controls.
- Verify all visible navigators, properties, docked/floating windows and dialog state survive an ordinary learner workflow.
- Verify stable signal identity, units, virtual timestamps and verdicts across all six workspaces.
- Verify save/reopen project, reset/replay, negative cases, multi-monitor/HiDPI resizing and clean window closing.
- Verify HIL classroom tutorial against a **specific official dSPACE release** using published product tutorials and, where available, a licensed installation.
- Do not advertise use of the simulation-only build as certified hardware-in-the-loop validation for production ECUs.

## Highest-priority next deliverables

1. Finish pane floating/redocking and add automated UI checks.
2. Make per-pane docking layouts persistent with tab groups and drag targets.
3. Add task/raster configuration and build-conflict exercises.
4. Add richer ControlDesk instruments, signal editor and recorder trigger chains.
5. Add CAN FD, ARXML/LDF and trace replay, then simulated XCP/UDS diagnostics.
6. Add guided exercises with on-screen success checks and artifact/evidence collection.
