# Official dSPACE public repository reference baseline

Build 47 integration uses independently implemented virtual hardware. The following public dSPACE repositories were inspected as workflow and interface references. Their repository metadata identifies Apache-2.0 licenses. No third-party source has been copied or linked into this change. A future dependency must have its own license/NOTICE and compatibility review.

| Repository / pinned revision | Reference workflow | Native implementation / pending gap |
|---|---|---|
| [ConfigurationDeskBusManagerMCP](https://github.com/dspace-group/ConfigurationDeskBusManagerMCP/tree/58fa4bc7c0c8e1e5891835391b8c6eabb3901ea3) | Create/open/backup project, add/activate applications, hardware topology, model ports, working views, conflict checks, build and deployment, matrices | Blank projects, one active application, selectable virtual board groups, connector/port edit, native topology interchange; processing units, executable model loading, full matrix management pending |
| [ControlDeskMCP](https://github.com/dspace-group/ControlDeskMCP/tree/49e3561b7162d1a20b2c1e9ce8b7d742b863501c) | Experiment lifecycle, variables, instruments, layouts, recorder, calibration and bus operations | Existing measurement workspace; experiment hierarchy, XCP and full bus navigation pending |
| [ModelDeskMCP](https://github.com/dspace-group/ModelDeskMCP/tree/cd9125ca6d408f9ab604af0ee0c0a28b247dbb1b) | Parameter sets, road and traffic scenarios, scene assets, test and capture comparison | Native scenario editor; road network and standards interoperability pending |
| [VeosMCP](https://github.com/dspace-group/VeosMCP/tree/50611342188354e9bdc926f46af9dae21fbad95b) | Simulator lifecycle, status and logs | Local Bench lifecycle; multi-rate runtime pending |
| [SystemDeskMCP](https://github.com/dspace-group/SystemDeskMCP/tree/4aced107a4c342a5357c1cef143f1efd8cc13eba) | AUTOSAR import and validation, compositions, V-ECU setup, FMU export | Pending; virtual observer domains are not executable AUTOSAR V-ECUs |
| [TestAutomationSDKMCP](https://github.com/dspace-group/TestAutomationSDKMCP/tree/b74e70e86a1535d88b763c6b4a0357ba7773c7c0) | Search SDK documentation for test authoring and execution | Native AutomationDesk runner; reusable libraries and standardized adapters pending |
| [AURELIONManagerMCP](https://github.com/dspace-group/AURELIONManagerMCP/tree/72684c3edb4902b4269fc7cf0965d3cd2c4db050) | Sensor-realistic simulation management | Native illustrative 3D view; sensor rendering pending |
| [veos-cosim-client](https://github.com/dspace-group/veos-cosim-client/tree/4f9dd3356efb074857253d0d4af1d56b572391bc) | C++ co-simulation client API | Reference for future co-simulation adapter; not a standalone VEOS runtime |

## ConfigurationDesk reference acceptance flow

The official tool reference documents project root, project creation/open/backup, application selection, hardware topology, model topology and port connections, working views/conflicts, application build/download, and communication matrix import. See [official grouped tools](https://github.com/dspace-group/ConfigurationDeskBusManagerMCP/tree/58fa4bc7c0c8e1e5891835391b8c6eabb3901ea3/docs/tools).

Native virtual workflow: New Project > Blank virtual rack > Project Manager > New application or select active > Virtual boards > Add device and pins > Add typed model ports > Signal Chain > Add function block and assign connections > Check conflicts > Build and load > Measurement > Automation. Save as .gshil. Import/export virtual board inventory as .gshil-topology.json (not .htfx). An application is a single selectable virtual configuration, not a multi-processor executable. Strict compiled CAN routing is enabled by default for blank applications; legacy sample configurations retain their former restbus behavior unless the operator enables strict mode.

## Format boundaries

The official references identify .htfx hardware topology and .arxml, .dbc and .ldf communication matrices. The current native virtual topology interchange is explicitly NOT .htfx. The existing DBC subset is executable and LDF is preview-only; ARXML and proprietary dSPACE project/application formats are not supported. Do not rename native JSON to a proprietary extension or claim interoperability without an actual round-trip against the vendor product.

The MCP servers wrap installed products and their interfaces. ConfigurationDesk, ControlDesk, SystemDesk and ModelDesk need the relevant installed/licensed product; VEOS and AURELION require their respective runtimes. This virtual tool must not depend on those installations. No copying of proprietary UI resources or vendor binaries. Maintain an independently branded interface and test every operation against its native runtime.

## Release gate

One integrated release candidate. Validate original regressions, new feature regressions, Windows GUI workflows and native format round trips; report gaps explicitly and close only tickets with completed acceptance criteria. No intermediate release marker for partial changes.

## Graphical signal-chain interaction

Drag a named external pin or model port from the signal-chain canvas onto a function block. The same checked connection operation is available from the block context menu for keyboard/mouse users. A direction mismatch, duplicate input source, missing pin or mixed/non-CAN pin collision is refused without modifying the connection; existing connections can be explicitly disconnected. The canvas only draws arrows for existing mappings. This is inspired by the official model-topology and working-view tool contracts, not a proprietary format. The independent GUI end-to-end blank-project acceptance remains a separate test requirement.

## Windows blank-project acceptance fixture

BLANK-UI-001 exercises the actual wizard, Project Manager dialogs, function properties, context-menu route actions (same core operation as drag/drop), build, platform Start/Stop, Automation library and properties, online supply-voltage check, automatic measurement and report. The harness supplies file paths to the same save/report writers rather than automating OS-native file pickers, and verifies project serialization. It is one virtual voltage/ADAS-plant workflow, not full BMS/ECM model fidelity or physical pointer-drag validation. Its exact-head Windows CI result is required before claiming this workflow passes.

## Executable periodic observer tasks (partial #30)

Configuration > Virtual tasks accepts name, period, offset, monitor variable, priority; the original three fields remain compatible. Runtime releases execute in timestamp order, lower priority number first for ties, with stable configuration order for equal priority. Optional read-only callbacks acquire actual platform variables with valid/invalid counts and min/max/last; use Refresh running schedule summary after running. Example: `Voltage, 5, 0, Vehicle/Input/SupplyVoltage, 1`. A 100 ms run yields 20 samples of the held 20 ms plant state. This is real observer dispatch, not a count formula. It does not advance the plant, bus or recorder independently; those and executable model callbacks remain open under #30. No claim of hardware deadlines. TASK-EXEC-001 and the Windows task-editor smoke check verify the behavior.

## Bus send types (partial #83)

The native DBC subset recognizes `onChange`/`on-change` (case-insensitive) and `GenMsgDelayTime` in milliseconds. An initial payload is sent when eligible; changed encoded payloads send at the next eligible virtual processing boundary. No periodic timeout is imposed on event messages. Bus Manager > Home > Send selected once queues a virtual frame for the next step of a built application; repeated requests coalesce, a coincident cyclic release is not duplicated, and disabled or scenario-suppressed sends are dropped. Unsupported automatic send types remain explicit warnings and manual-only. Multi-matrix/channel routing remains open. BUS-83-CHANGE verifies behavior. No physical CAN transmission or full DBC send-type conformance claimed.

## Electrical error automation (partial #32, LL-02/LL-08)

Official references: [AutomationDesk training](https://www.dspace.com/en/pub/home/support/suptrain/test_automation/adesk.cfm), Failure simulation (ASAM XIL API EES Port); [Electrical Error Simulation, Release 2023-A, May 2023](https://www.dspace.com/en/inc/home/support/documentation.cfm?Language=en-us&Release=RLS2023-A&externalid=Section_24cae7d1-1e95-4596-886d-6ac20e168f89_--_&helpsetid=ControlDeskElectricalErrorSimulation); [tutorial catalogue](https://www.dspace.com/en/pub/home/medien/videos/tutorials/electrical-error-simulation.cfm) (description only, playback not verified). Build a connected AI 1 route, then Automation > Electrical errors > Set / clear pin fault, choose IO/AI1/Fault or alias, set 1=open, 2=ground, 3=supply, 0=clear. Wait 0.02 s and check the model input; clear and verify recovery. Reports identify transition. Disconnected routes and fractional codes are rejected. Offline runs are isolated; online faults remain latched until clear or reset. Numerical simulation only, not ASAM EESPort conformance, physical FIU, or distinct open/ground electrical physics. Parallel execution and debugger remain open. Tests AUT-EES-001, AUT-EES-UI-001, AUT-CALC-APP-001.
