# Global Scalar HIL Workbench: workflow and stability review

Scope: compare the independent Windows trainer against published dSPACE
product documentation. No licensed tool or physical ECU bench was operated.
The fixed-step simulation is for training, not real-time ECU acceptance.

## Project files and commands

Start in any workspace and select **File → Project**. The four commands are
**New project**, **Open project**, **Save project**, and **Save as**.

| Where | Input | Output or effect |
|---|---|---|
| File → Project | `.gshil` or a native project saved as `.json` | `.gshil`; contains signal chain, DBC text, mappings, scenarios, sequences, layouts, calibration |
| Bus Manager → Communication Matrix → Import DBC | `.dbc` | Native project embeds the database; use Mapping → Apply mapping, then save the project |
| Bus Manager → Home → Export ASC log | None | `.asc` bus trace |
| Configuration → build/export application description | Native project signal chain | `.rta.txt` description only; not a deployable dSPACE application |
| Scenario → Scenario → Exchange | Native scenario `.json` | Scenario JSON |
| Automation → Project → Exchange | Native sequence list `.json` | Sequence JSON; execution report `.html` and regression results `.csv` are separate |
| Measurement → Calibration | Native calibration data-set `.json` | Calibration JSON; captured signals export separately to `.mf4` or `.csv` |
| Motion → scene commands | Native scene `.json` | Scene JSON; keep alongside the project if sharing the scene |

The Project Manager pane navigates model objects or sequences. It is not a
general file browser. Capture and presentation files are not automatically
embedded in the native project. Share the exports alongside the project.

## Workflow parity and quality gates

| Vendor workflow | Workbench behavior and next acceptance test |
|---|---|
| [ConfigurationDesk](https://www.dspace.com/en/pub/home/support/suptrain/cfdesk.cfm): connect models, I/O and hardware; build a real-time application | Virtual signal-chain only. Verify validate/build/reopen with a mapping conflict. SLX/MDL, FMU, SIC and BSC are not imported. No hardware deployment. |
| [Bus Manager](https://www.dspace.com/en/pub/home/products/hw/simulator_hardware/scalexio.cfm): configure and monitor supported vehicle networks | Virtual CAN restbus. Verify duplicate signal names, short periods, extended IDs, invalid mappings and independent ASC parsing. Do not equate CAN FD trace output to accurate physical CAN FD arbitration, timing or hardware support. LIN, FlexRay, Ethernet and ARXML import remain future work. |
| [ControlDesk](https://www.dspace.com/en/pub/home/products/sw/experimentandvisualization/controldesk.cfm): experiments, instrumentation, MDF recording, ECU measurement and calibration | Virtual instruments, trigger, data-set and MF4 workflows. Compare signal units, timebase, recorder channels and output in an independent reader. Production XCP/CCP, A2L and ODX workflows are not provided. |
| [AutomationDesk](https://www.dspace.com/en/ltd/home/products/sw/test_automation_software/automationdesk.cfm): graphical automation with reusable standard interfaces | Virtual sequences with HTML verdicts. Verify a custom DBC and mappings affect offline results exactly as configured, failures don't mutate the live bench, and virtual timing is deterministic. No full ASAM XIL provider or physical ECU integration. |
| Scenario/Motion | Virtual lead vehicle, traffic and playback. Treat model collisions and timing as simulated results, not evidence of production ADAS behavior. Keep scenario and motion scene file formats distinct. |

Use an explicit release tag only after branch regression and retained Windows GUI
smoke evidence. Keep the baseline and exported evidence with the test project.

## Build 58 review fixes (#170–#173)

- **Reset restarts the maneuver (#170).** A platform reset returns the lead vehicle to the downloaded scenario. An online write to `Environment/LeadSpeed` holds only until the next reset or scenario download.
- **Damaged or foreign files (#171).** Open project, import sequences, import scenario, import topology, load data set and replay capture report a file that is not JSON, is truncated or has a wrongly typed field in the Message Viewer. The open project and the platform are unchanged.
- **DBC import (#172).** Multi-line `CM_` comments are skipped up to their closing quote. Timing attributes written as decimals (`10.0`, `1E+01`) import; fractional values round to 1 ms with a warning. Overlapping signals in a plain message import with a warning naming both signals.
- **Online run loop (#173).** After a stall the platform runs one bounded catch-up burst (25 steps) and drops the remaining backlog with a Message Viewer line. It no longer replays the backlog at several times real time. This is still not hard real time.
