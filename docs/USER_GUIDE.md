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
- **Separate windows:** like the dSPACE tools, every tool can run in its own window. Click ⧉ in the quick access toolbar (or right-click the tool's tab ▸ *Open in separate window*). Closing that window docks the tool back.

## 4. Workflow (same order as a HIL bench)
1. **Configuration** — check the signal chain, then *Home ▸ Build real-time application*. Errors in the Conflicts Viewer block the build. Click a block or table row to edit it in the Properties Browser.
2. **Bus Manager** — inspect the communication matrix (RADAR, ESP and the ACC under test). *Communication Matrix ▸ Import DBC* loads your own file. Check the signal mapping.
3. **Scenario** — select a scenario, adjust the parameter set, maneuver, traffic or faults, then *Home ▸ Download* or *Download & start*.
4. **Measurement** — *Home ▸ Go online / start*. Select variables in the Variable Browser, pick an instrument in the Instrument Selector and double-click to place it. Drag instruments on the layout; *Layouting ▸ New layout* adds another layout tab. Select an instrument to edit its title or fix the plotter's Y axis in Properties. Edit the *Working page* column to calibrate; *Calibration ▸ Reference page* restores defaults. Record with *Start/Stop recording*. In *Measurement configuration* you can set the raster, a start trigger (for example `Environment/Gap < 30`), a pre-trigger time, a stop trigger and an automatic duration limit. For each signal trigger, choose **Becomes true** (the default rising edge), **Becomes false** (falling edge), or **Is true (legacy)** (the old level-sensitive behavior, including immediate firing). Edges compare the Boolean condition at successive recording samples; the first sample establishes its initial state, so a condition already true alone will not start or stop an edge-triggered recording. Stop edges before the start edge are ignored. Recordings appear in the Measurement Data Pool; double-click one (or *Show recording*) to display it with a measurement cursor, or export it to MF4 or CSV.
5. **Motion** — watch the scenario in 3D. *Crossing scenario* and *Cut-in scenario* load model scenarios whose traffic the radar and AEB see. *Playback ▸ Record* captures the animation while the platform runs; afterwards use *Play* or drag the timeline to replay it offline, then *Back to online*.
6. **Automation** — select a sequence in the Project Manager, add blocks from the Library Browser, edit them in Properties, then *Home ▸ Execute* or *Execute all*. *If* and *Loop* are inserted together with their *End if* / *End loop*; blocks between them are indented. *Ramp* changes an input linearly over time (stimulus). *Generate report* writes an HTML report.

Save everything with *File ▸ Save project* (`.gshil`).

## 5. Experiments
**ACC following:** scenario *Manual follow (default)*, Download & start. Ego settles behind the 50 km/h lead at about 23.8 m. Move the lead speed slider in *Scenario ▸ Home ▸ Online control*.

**Stopped vehicle:** *Stopped vehicle 50 km/h* stops without contact. *Stopped vehicle 100 km/h* collides: with TTC 1.5 s and −6 m/s² the AEB only avoids closing speeds below about 65 km/h. The status bar and Motion telemetry show the collision and impact speed.

**Radar dropout vs. CAN message loss:** *Radar dropout* makes the sensor report invalid for 5–8 s. *Radar CAN message loss* stops the radar frame instead; the ACC detects the receive timeout after 3 cycles (60 ms) and substitutes invalid. In Bus Manager ▸ Manipulation you can force `RDR_ObjValid = 0` or switch `RDR_Object` off manually.

**Calibration:** in Measurement set `Parameters/TimeGap` to 2.5 on the working page and run *Manual follow*: the following distance grows. `TC_CAL_TimeGap` automates this.

**Multi-ECU practical labs:** Automation → Project → Practical ECU labs adds six runnable examples with separate fixtures and measured captures. See the [practical lab guide](PRACTICAL_HIL_LABS.md) for BMS, ECM, ABS, BCM, gateway and voltage diagnostic procedures, expected results and limitations.

## 6. Automated verification
- Model and toolchain tests: `dotnet run --project tests/Hil.SmokeTests/Hil.SmokeTests.csproj -c Release -- results.csv` (exit code 0 = all checks passed), or *Automation ▸ Home ▸ Regression suite*.
- GUI smoke test (Windows): `dotnet run --project tests/Hil.UiSmoke/Hil.UiSmoke.csproj -c Release -- screenshots`.
See TEST_CATALOG.md.

## 7. Manual GUI checklist
1. Open every tool tab; resize panes with the splitters.
2. Configuration: build succeeds; set two functions to the same resource → error in the Conflicts Viewer, build blocked.
3. Measurement: start, add a Time Plotter for two variables, drag it, record 5 s, export MF4 and open it in an MDF viewer.
4. Scenario: download *Pedestrian crossing*, start, switch to Motion and observe AEB braking.
5. Automation: Execute all → 10/10 passed; open TC_ACC_LeadSpeedSweep and check the loop indentation; generate the HTML report.
5a. Motion: Record, run 10 s, Stop recording, drag the timeline, Back to online.
5b. Open Measurement in its own window and close it again; it docks back.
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

### Packaging a Windows release

Pull requests and pushes to main still run the repository CI workflow. Publishing a Windows ZIP requires an explicit, unused `build-*` tag or a reviewed version change in `packaging/release-version.txt` on main. Both routes run virtual and Windows GUI checks before publication. A manual package workflow run produces an Actions artifact only.

- [dSPACE workflow and file-format parity audit](DSPACE_WORKFLOW_FILE_FORMAT_AUDIT.md)

- [Motion traffic: place props, create model actors, and validate scenarios](MOTION_TRAFFIC.md)

### DBC multiplexed messages

This virtual Bus Manager supports one unsigned integer **M** selector per message and simple **m0**, **m1**, … branch markers. The selector's wire value (raw bits, before scaling) picks the branch. Map the selector to a model source or force its physical value in Signal manipulation, just as for other DBC signals. The trace and Properties show common signals and only the active branch; if no branch matches the raw selector, only common signals appear. An inactive branch does not overwrite its model destination. You can preconfigure its override, but the override sends nothing until the branch is active. Keep one BusToModel source per destination.

On frame loss, the existing timeout is three message cycles: before the first frame, only common signals can get timeout substitutes; after a frame, common signals and only its last selected branch are supervised. If the last selector had no matching branch, only common signals are supervised. Receipt of a new branch drops the prior branch's timeout state without writing to the inactive destination. Extended `SG_MUL_VAL_` ranges, nested selectors and overlapping fields that can be active together are rejected at import. This is software-only, not physical bus verification.

### Opening projects with old unqualified DBC mappings

If a saved bare signal name now exists in multiple DBC messages, the native project opens in bus mapping repair mode. In **Bus Manager → Signal mapping**, find the legacy rows and their candidate **Message/Signal** names, select the intended candidate in the **Signal** column, and choose **Mapping → Apply mapping**. Save the project after repair. Until then virtual start and offline sequence execution are blocked, even with the restbus disabled. Saving without applying a repair preserves the unresolved mapping; importing or replacing the DBC is blocked to avoid discarding it accidentally.

### Virtual CAN trace capture and replay

In Bus Manager, **Save virtual capture** saves the monitor's retained frames to a native
*.gscan file (up to 5,000 frames). The first saved frame is time zero; original frame spacing,
encoded arbitration IDs and bytes are preserved. This is not ASC or ASAM MDF bus logging.

**ECU roles.** In the Communication Matrix each ECU is either simulated by the restbus or the device under test.
The simulator transmits the frames of simulated ECUs (**Tx**) and receives the frames of the device under test
(**Rx**); the bus monitor and the ASC export show this direction. The training matrix starts with ACC under
test, an imported DBC with every ECU simulated. Select an ECU and choose **Communication Matrix ▸ Toggle ECU
role** to change it; the choice is saved in the project. In this virtual bench the ACC is itself a model, so the
role only changes the direction shown, not who computes the signals. Test: BUS-ROLE-001.

**Arm virtual replay** also accepts a Vector ASC log (`*.asc`) recorded with another tool — CANoe/CANalyzer,
python-can, or this tool's own **Export ASC log**. Classical CAN and CAN FD data frames of the first channel in
the log are loaded (hexadecimal or decimal base, absolute or relative time stamps); the first frame becomes time
zero. Remote frames, error frames, status lines and other channels are not replayed, and at most 5,000 frames
are loaded; the Message Viewer states what was loaded and what was left out. Tests: ASC-IMPORT-001…003,
ASC-REPLAY-001 (the first uses a log written by python-can).

Stop the virtual platform, choose **Arm virtual replay**, select that file and start the platform.
The virtual receive path replays matching IDs and payload lengths through the currently loaded DBC.
Unmatched frames appear in Trace as unmapped; no mappings are invented. Replay replaces periodic
restbus generation while armed. On completion it remains armed; choose **Stop virtual replay**
to resume ordinary virtual restbus. Reset cancels replay. The file does not connect to real CAN,
and MF4 measurement export remains a separate scalar recording workflow.

### Virtual A2L metadata

To export the virtual model's variable descriptions, use **Measurement → Calibration → Export virtual A2L**. See [virtual A2L export and limits](VIRTUAL_A2L.md). This does not export calibration values or usable ECU addresses.

## Learning Lab — virtual CPU timing

In Configuration, open **Timing learning lab** and compare the nominal and overloaded examples. Edit task periods, offsets and simulated execution costs to analyze load, delay and deadline misses. This is independent of the live plant. See [the timing exercise](LEARNING_LAB_TIMING.md) for expected results and knowledge checks.

## Learning Lab — virtual I/O rack

Open Configuration → Virtual rack lab, build the default signal chain and follow [Lab 02](LEARNING_LAB_VIRTUAL_IO.md). IO/ variables are available in Measurement and Automation; the virtual pin override is opt-in. This is a software fault model, not a physical I/O driver.

## Learning Lab — shared online automation

Select **Run on platform** in Automation for a sequence whose first block loads a scenario. Keep Measurement recording enabled to capture on the same bench, or disable it and use the separate automation evidence. Use Abort or Stop to cancel. Interrupted or failed live sequences that change virtual power commands disclose retained or pending state in their evidence; the virtual clock is not advanced to force recovery. Restore commands or reset the platform before the next run. See [Lab 03](LEARNING_LAB_LIVE_AUTOMATION.md).

## Learning Lab — independent display trigger

Select a Time Plotter and configure its display acquisition properties. Leading raster, trigger condition, pre-trigger and repeat/single-shot are independent of Measurement recorder settings. See [Lab 04](LEARNING_LAB_PLOT_TRIGGER.md).

## Learning Lab — AutomationDesk evaluation, test steps and reports (#80)

**Evaluation library.** Automation ▸ Library Browser ▸ *Evaluation library (recorded signals)* adds blocks that evaluate the signals recorded since the last *Load scenario*, at the full 20 ms rate. Outside loops, times are phase-relative; inside loops, they are relative to the current innermost iteration (a scenario download resets the origin). The report shades the corresponding phase-time window and records both time bases. A loop must record at least one platform step before evaluation. At phase time zero, instantaneous setup writes refresh the initial sample in both evaluation and ordinary phase capture; later iteration boundaries retain the sampled state from the preceding platform step. Use Time = 0.02 s to exclude that boundary if applying a new stimulus there. Record first (*Wait*), then evaluate; a window that is not yet recorded gives an Error that says so. *Time … Time 2* is the window (Time 2 = 0 means "until now").

| Block | Passes when | Fields |
|---|---|---|
| Eval: band | Variable stays within Value … Value 2 in the window | Variable, Value, Value 2, Time, Time 2 |
| Eval: reference | Variable stays within the reference ± max(Tolerance, Value 2 % of reference) | Text = `linear: 0=100; 30=100`, `step: …` or `variable: Group/Name` |
| Eval: event delay | after *Variable Operator Value* first holds, *Variable 2 Operator 2 Value 2* holds within Limit s | Variable, Operator, Value, Variable 2, Operator 2, Value 2, Limit |
| Eval: rise time | 10–90 % rise towards Value after Time is ≤ Limit | Variable, Value, Time, Time 2, Limit |
| Eval: settling | Variable enters and stays in Value ± Tolerance within Limit s after Time | Variable, Value, Tolerance, Time, Time 2, Limit |

Each evaluation block's report entry has a plot: the signal over the phase with the window shaded, limits or reference dashed, and markers for the first violation, trigger, event, 10 %/90 % or settling instant.

**Test steps (Framework Builder style).** *Project ▸ Templates ▸ New from template* creates a test with the steps Setup, Stimulus, Evaluation and Cleanup. A *Step* block (Library ▸ Test framework) starts a step; blocks below it belong to it until the next step. Steps must be at the top level. If a block ends with an Error, execution continues with the **Cleanup** step (once); steps in between are reported as *Not run*. Failed checks do not skip anything. The Result Browser and reports show a verdict per step. *Sequence ▸ Test steps ▸ Export step / Import step* saves one step as a `.gsstep.json` file and inserts it into another test (validated against that project's variables and scenarios). *Evaluation example* creates `TC_EVAL_LeadBraking`, which fails its speed reference check by design so the plot shows where.

**Report library.** Properties ▸ *Report library* selects the report contents: step verdicts, block evidence table, evaluation plots, signal plots per phase and setup fingerprint. *Home ▸ Report ▸ Generate report* writes HTML and *PDF report* writes PDF with the same options (A4, standard fonts; written by the tool itself). Tests: TC-AUT-08, TC-AUT-09, TC-AUT-10 and EVAL-LIB-001, plus the Automation UI self-check. Software-only training evaluation; no AutomationDesk library, XIL conformance or certified report format is claimed.

Evaluation evidence validity is scoped to the selected phase-time window. Event-delay checks require valid trigger evidence in the trigger window and event evidence from the trigger through its deadline. Invalid samples outside these ranges are counted but do not change the verdict; report curves retain gaps. Invalid required samples produce Error. Regression: EVAL-WINDOW-138.

Simulation-only radar-validity input: the requested value from the model input is ANDed with sensor health and the scenario radar-invalid fault. A fault forces effective validity to zero; recovery restores the requested value, not an unconditional one. Online writes cannot bypass a sensor fault. This behavior is documented in the ConfigurationDesk conflict/build information. Regression CFG-SIMIO-RADAR-137.

Model-to-bus data quality: invalid active source values suppress their frames without stopping the live experiment or Automation. Configuration mapping errors remain fatal. Bus Navigator identifies suppressed messages; the event journal records one start/end per affected qualified signal on transmission attempts, and automation block evidence records transitions. A switched-off message retains its last suppression status until reevaluated or reset. Valid transmission (including an explicit override or multiplex branch change) ends that suppression; it does not certify the original expression has recovered. Regression BUS-QUALITY-136.

### Offline test batches and live CAN monitoring

Execute offline and Execute all now show a responsive progress dialog with Abort. Project edits are locked until the isolated worker completes; canceled sequence evidence has an Aborted verdict, and later batch sequences are skipped. A new batch supersedes the previous results of every selected sequence; skipped sequences have no current evidence and are omitted from reports. In Measurement → Bus Navigator → Live frame monitor, the latest 300 matching retained frames show time, ID, message, direction, byte count, data and decoded signals. The monitor can filter to the selected message or show all; the bus retains up to 5000 frames. Capture/replay/ASC export remain in Bus Manager. The published package does not implement physical interfaces.

Automation → Project → Templates → AEB regression example adds four scenarios and a test sequence; see [AEB reference regression](AEB_REFERENCE_REGRESSION.md) for measured criteria and limits. **Controlled AEB lab** creates three additional trigger-positive sequences (20/40/50 km/h). Run each offline after building the current application, inspect the event and band plots, and compare with the original reference's genuine unobserved-trigger failures. The lead-speed step is synthetic, not a physically realistic maneuver. See [First-run learner lab](LEARNER_QUICKSTART.md).
