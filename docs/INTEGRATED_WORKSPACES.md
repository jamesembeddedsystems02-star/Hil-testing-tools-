# Integrated engineering workspaces

This is an independent educational virtual bench, not an official dSPACE tool.

The Home page and left toolchain explorer open six workspaces in one window. The top menu and command toolbar provide run, stop, reset, independent tests and CSV export. Drag the two vertical splitters to resize the explorer, central workspace and signal inspector.

| Workspace | Current implementation |
|---|---|
| Configuration | Fixed, read-only virtual signal chain; target and step description |
| Measurement | Live numerical values, ego/lead speed trends, gap trend, recent samples |
| Automation | Seven independent model tests and CSV export |
| Scenario | Lead speed slider and radar validity toggle |
| Motion | Fixed 2D vehicle schematic with live readouts; no 3D animation |
| Bus Manager | Read-only virtual model signal catalog; no CAN/LIN frames or DBC import |

Right-click the tool explorer to open a workspace; Configuration and Bus Manager to navigate to related tools; Measurement to run, stop or reset; Automation results to run the suite or export CSV; Signal inspector to navigate or reset.

## Windows GUI acceptance checklist (manual, not yet executed)

1. Launch the application and open each of the six workspace links from Home and the explorer.
2. Drag both splitters; verify window remains usable.
3. Start simulation, open Measurement, confirm three live readouts and both plots update. Change lead speed in Scenario, return to Measurement, verify same running target.
4. Disable radar validity, observe Radar unavailable after an update, then re-enable.
5. Stop, verify samples freeze. Reset, verify initial values and empty history.
6. Open Automation, run independent tests, verify all seven result rows, export CSV and compare.
7. Exercise each context menu and verify actions operate as described.
8. Capture actual Windows screenshots of Home and the six workspaces; label them with the tested commit.

The plot window shows up to ten seconds of virtual time; traces are clipped at the configured display scales (160 km/h and 100 m). Desktop timing is not hard real time.

Physical I/O, real hardware configuration, fully floating/dockable panels, graphical wiring/sequence editing, actual CAN/LIN networking and 3D rendering remain unimplemented.
