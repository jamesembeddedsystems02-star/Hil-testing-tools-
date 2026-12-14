# Developer Guide — architecture and source files

## Architecture
```mermaid
flowchart TD
  subgraph Desktop[Hil.Desktop - WPF]
    MW[MainWindow: quick access, tool tabs, Message Viewer] --> VM[WorkbenchViewModel]
    CV[ConfigurationView] --> VM
    MV[MeasurementView + Instruments] --> VM
    AV[AutomationView] --> VM
    SV[ScenarioView] --> VM
    MO[MotionView] --> VM
    BV[BusManagerView] --> VM
  end
  VM --> BENCH[Bench: virtual platform]
  VM --> PRJ[HilProject .gshil]
  subgraph Core[Hil.Core - cross-platform]
    BENCH --> SIM[Simulation: ACC/AEB + plant + traffic]
    BENCH --> SCN[ScenarioDefinition]
    BENCH --> BUS[VirtualCanBus: DBC, codec, restbus]
    BENCH --> VAR[VariableRegistry: XIL-style port]
    BENCH --> REC[Recorder → CSV / MF4]
    AUTO[SequenceRunner] --> BENCH2[fresh offline Bench]
    CHAIN[SignalChainProject] --> VAR
  end
  AV --> AUTO
  CV --> CHAIN
  CLI[Hil.SmokeTests] --> SUITE[VirtualTestSuite]
  UI[Hil.UiSmoke] --> MW
```

`Hil.Core` has no WPF dependency; all behaviour is tested there. `Hil.Desktop` only presents it. The live workbench and the automation runner use separate `Bench` instances, so test execution never disturbs the running experiment.

## Platform step (every 20 ms of virtual time)
1. Scenario: apply the active lead maneuver segment (ramp at its acceleration) unless the lead is under manual control.
2. Sensor truth: radar valid = sensor healthy and no `RadarInvalid` fault window.
3. Bus cycle: cyclic messages due at this time are packed from mapped variables, traced and delivered; `BusToModel` mappings write into the model; missing frames for more than 3 cycles write the timeout substitute. `RadarMessageLoss` faults suppress `RDR_Object`.
4. Model step (ACC/AEB controller and plant).
5. Recorder capture (every `Downsample` steps).

The desktop timer ticks every 100 ms and executes five steps (soft real time; Windows timer jitter applies). Automation runs steps as fast as possible.

## Model
SI units internally. Defaults: ego 22.22 m/s, lead 13.89 m/s, gap 40 m, set speed 22.22 m/s. Calibratable parameters (`ModelParameters`, defaults reproduce the original model exactly):

- Target = nearest in-path object ahead within `SensorRange` (lead vehicle or traffic object with |lateral| ≤ 0.95 m + object half-width).
- Desired gap = `StandstillGap` + `TimeGap` × ego speed.
- ACC acceleration = min(`KpSpeed`(set − v), `KpGap`(target distance − desired gap) − `KdRelative` × closing speed), clamped to [`DecelMax`, `AccelMax`].
- AEB: closing and distance/closing < `AebTtc` → `AebDecel`.
- Radar invalid → acceleration 0, mode *Radar unavailable* (original behaviour).
- Collision: the lead gap or an in-path object's distance crosses zero → latched `Collision`, impact speed recorded, ego held at the struck object's speed.
- Traffic objects move longitudinally at constant speed from t = 0 and laterally from `Start` for `Duration`.

These are educational constants, not production calibrations.

## Signal dictionary (variable paths)

| Path | Unit | Kind |
|---|---|---|
| Simulation/Time, Simulation/Collision, Simulation/ImpactSpeed | s, -, km/h | measurement |
| Plant/EgoSpeed, Plant/EgoAccel, Plant/EgoTravel | km/h, m/s², m | measurement |
| Environment/LeadSpeed | km/h | input (writing switches to manual lead control) |
| Environment/Gap | m | measurement |
| Environment/RadarSensorOk | - | input |
| Sensor/Radar/ObjDistance, ObjRelSpeed, ObjValid, TTC | m, m/s, -, s | measurement |
| ACC/RadarValidIn | - | input (written by CAN `RDR_ObjValid`) |
| ACC/SetSpeed | km/h | input |
| ACC/Mode (0 Ready, 1 ACC, 2 AEB, 3 Radar unavailable, 4 Collision), ACC/AccelRequest, ACC/AebActive | -, m/s², - | measurement |
| Parameters/TimeGap … Parameters/SensorRange | various | calibration parameter |

## File inventory

| Path | Responsibility |
|---|---|
| src/Hil.Core/Simulation.cs | Sample record, ACC/AEB controller, plant, traffic targets, collision; SceneMotion for visual decorations |
| src/Hil.Core/ModelParameters.cs | Calibration parameters; TrafficObject |
| src/Hil.Core/VirtualBenchConfig.cs | Validated initial conditions |
| src/Hil.Core/Bench.cs | Virtual platform: execution order, variable registry |
| src/Hil.Core/VariableRegistry.cs | Variable metadata and read/write port |
| src/Hil.Core/Scenario.cs | Scenario definition, validation, JSON, built-in library |
| src/Hil.Core/Recorder.cs, Mdf4Writer.cs | Recorder, CSV and ASAM MDF 4.10 export |
| src/Hil.Core/Bus/Dbc.cs, CanCodec.cs, VirtualCanBus.cs | DBC parser, Intel/Motorola codec, restbus, manipulation, trace, ASC export |
| src/Hil.Core/Automation.cs | Blocks, sequence runner, built-in sequences, JSON, HTML report |
| src/Hil.Core/SignalChain.cs | Devices, function blocks, model ports, conflict check, build |
| src/Hil.Core/HilProject.cs | Project file and instrument layout |
| src/Hil.Core/VirtualTestSuite*.cs | Regression tests |
| src/Hil.Desktop/MainWindow.xaml | Frame: quick access toolbar, tool tabs, Message Viewer, status bar |
| src/Hil.Desktop/App.xaml | Shared styles (ribbon tabs, File tab, tool tabs) |
| src/Hil.Desktop/Ui.cs | Ribbon, pane, table and layout helpers; icon glyphs |
| src/Hil.Desktop/WorkbenchViewModel.cs | Platform timer, commands, project load/save, messages |
| src/Hil.Desktop/*View.cs, Instruments.cs, RecordingWindow.cs | One view per workspace; ControlDesk-style instruments; recording viewer |
| tests/Hil.SmokeTests | Console regression runner |
| tests/Hil.UiSmoke | Windows GUI smoke test; each view implements `ISelfCheck` |

## Development workflow
Create a feature branch from `main`, add or update tests, run `Hil.SmokeTests` locally and let CI build the WPF app and run the GUI smoke test on Windows. Trigger the `Build and virtual tests` workflow manually with *print_screenshots* to get screenshots in the log; they are also uploaded as the `ui-screenshots` artifact. Open a pull request to `main`; merging to `main` publishes a portable release.

## Planned extensions
See DSPACE_GAP_REVIEW.md section 3 for the remaining gaps per tool.

## Virtual timing teaching model

`Hil.Core/VirtualTimingLab.cs` implements a deterministic, non-preemptive, single-CPU event simulation independent of `Bench` and its 20 ms plant. It models configured virtual execution costs, not actual OS timing. The Configuration UI uses the same engine as `TIMING-LAB-001..003`. See [roadmap](HIL_LEARNING_LAB_ROADMAP.md) for future scheduler integration.

## Virtual I/O rack

`VirtualIoRack` compiles non-CAN channels from the signal chain. Inputs are applied before `Model.Step`; outputs sampled before recorder capture. Channel controls are registered under IO/. The override is opt-in and cleared on reset; all channels disconnect on application unload. See [virtual I/O lab](LEARNING_LAB_VIRTUAL_IO.md) for the bounded numerical model and limitations.
