# Global Scalar HIL Testing Setup — User Guide

## 1. Purpose and scope
An independent, dSPACE-inspired Windows workbench for learning the HIL test workflow on a virtual platform. It contains an educational ACC/AEB controller, a longitudinal vehicle plant, scenario traffic and a virtual CAN bus. It is not a dSPACE product and has no physical ECU connection.

## 2. Installation
**Portable package:** download `Global-Scalar-HIL-Testing-Setup-win-x64.zip` from [GitHub Releases](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/releases), extract the whole archive and double-click `Run-HIL.bat` or `Hil.Desktop.exe`. No SDK or Git needed on Windows x64.

**From source:** install the .NET 10 SDK and Git, then in PowerShell:

```powershell
dotnet --list-sdks
git clone https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-.git
cd Hil-testing-tools-
dotnet run --project src/Hil.Desktop/Hil.Desktop.csproj
```

## 3. Window layout
- **Quick access toolbar** (top left): new/open/save project, start/stop/reset the platform. Right side: loaded application, active scenario, run state.
- **Tool tabs:** Home, Configuration, Measurement, Automation, Scenario, Motion, Bus Manager. Every tool works on the same running platform.
- **Ribbon** in each tool: blue **File** tab (project and platform commands), **Home** and tool-specific tabs.
- **Panes:** navigator on the left, working area in the centre, properties on the right. Drag the splitters to resize.
- **Message Viewer** (bottom): every command, warning and error with a time stamp.
- **Status bar:** run state, controller mode, virtual time, lead control, recorder and bus state.

## 4. Workflow (same order as a HIL bench)
1. **Configuration** — check the signal chain, then *Home ▸ Build real-time application*. Errors in the Conflicts Viewer block the build. Click a block or table row to edit it in the Properties Browser.
2. **Bus Manager** — inspect the communication matrix (RADAR, ESP and the ACC under test). *Communication Matrix ▸ Import DBC* loads your own file. Check the signal mapping.
3. **Scenario** — select a scenario, adjust the parameter set, maneuver, traffic or faults, then *Home ▸ Download* or *Download & start*.
4. **Measurement** — *Home ▸ Go online / start*. Select variables in the Variable Browser, pick an instrument in the Instrument Selector and double-click to place it. Drag instruments on the layout. Edit the *Working page* column to calibrate; *Calibration ▸ Reference page* restores defaults. Record with *Start/Stop recording*; recordings appear in the Measurement Data Pool and export to MF4 or CSV.
5. **Motion** — watch the scenario in 3D. *Crossing scenario* and *Cut-in scenario* load model scenarios whose traffic the radar and AEB see.
6. **Automation** — select a sequence in the Project Manager, add blocks from the Library Browser, edit them in Properties, then *Home ▸ Execute* or *Execute all*. *Generate report* writes an HTML report.

Save everything with *File ▸ Save project* (`.gshil`).

## 5. Experiments
**ACC following:** scenario *Manual follow (default)*, Download & start. Ego settles behind the 50 km/h lead at about 23.8 m. Move the lead speed slider in *Scenario ▸ Home ▸ Online control*.

**Stopped vehicle:** *Stopped vehicle 50 km/h* stops without contact. *Stopped vehicle 100 km/h* collides: with TTC 1.5 s and −6 m/s² the AEB only avoids closing speeds below about 65 km/h. The status bar and Motion telemetry show the collision and impact speed.

**Radar dropout vs. CAN message loss:** *Radar dropout* makes the sensor report invalid for 5–8 s. *Radar CAN message loss* stops the radar frame instead; the ACC detects the receive timeout after 3 cycles (60 ms) and substitutes invalid. In Bus Manager ▸ Manipulation you can force `RDR_ObjValid = 0` or switch `RDR_Object` off manually.

**Calibration:** in Measurement set `Parameters/TimeGap` to 2.5 on the working page and run *Manual follow*: the following distance grows. `TC_CAL_TimeGap` automates this.

## 6. Automated verification
- Model and toolchain tests: `dotnet run --project tests/Hil.SmokeTests/Hil.SmokeTests.csproj -c Release -- results.csv` (exit code 0 = all 45 passed), or *Automation ▸ Home ▸ Regression suite*.
- GUI smoke test (Windows): `dotnet run --project tests/Hil.UiSmoke/Hil.UiSmoke.csproj -c Release -- screenshots`.
See TEST_CATALOG.md.

## 7. Manual GUI checklist
1. Open every tool tab; resize panes with the splitters.
2. Configuration: build succeeds; set two functions to the same resource → error in the Conflicts Viewer, build blocked.
3. Measurement: start, add a Time Plotter for two variables, drag it, record 5 s, export MF4 and open it in an MDF viewer.
4. Scenario: download *Pedestrian crossing*, start, switch to Motion and observe AEB braking.
5. Automation: Execute all → 9/9 passed; generate the HTML report.
6. Bus Manager: force `RDR_ObjValid = 0` while running → mode *Radar unavailable*; release → ACC.
7. Save, close, reopen the project; layout, calibration and scenarios are restored.

## 8. Troubleshooting

| Symptom | Check |
|---|---|
| dotnet not recognized | Install the SDK; reopen PowerShell |
| NETSDK1045 | Confirm a 10.0 SDK is listed |
| Values do not change | Press Start (quick access toolbar) |
| Collision latched | Reset the platform or download a scenario |
| Bus mapping rejected | The Message Viewer names the unknown signal or read-only variable |
| UI differs from this guide | Pull the latest main; report the commit SHA and a screenshot |

## 9. Safety and limitations
Do not connect ECU pins, power supplies, actuators or fault-injection relays. There are no physical I/O drivers, no hard real-time guarantee and no electrical protection. Educational models only — see HARDWARE_ROADMAP.md before any hardware work.
