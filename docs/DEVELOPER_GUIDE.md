# Developer Guide — architecture and source files

## Architecture
```mermaid
flowchart TD
  UI[WPF XAML views] --> VM[WorkbenchViewModel]
  VM --> SIM[Hil.Core Simulation]
  VM --> SUITE[VirtualTestSuite]
  CLI[Hil.SmokeTests console] --> SUITE
  SUITE --> SIM
  SUITE --> CSV[CSV evidence]
  CI[GitHub Actions] --> CLI
  CI --> UI
```

Core is independent of WPF; the desktop and console test project depend on Core. This separation allows later replacement of a virtual simulation backend with a separately verified target API without duplicating all UI logic. That API is not implemented yet.

## File inventory
| Path | Responsibility |
|---|---|
| README.md | Repository entry point |
| .gitignore | Excludes build and user files |
| .github/workflows/ci.yml | Windows release build, console tests and CSV artifact |
| src/Hil.Core/Hil.Core.csproj | .NET 10 class library |
| src/Hil.Core/VirtualBenchConfig.cs | Validated initial virtual scenario parameters |
| src/Hil.Core/Simulation.cs | Sample record, reset and fixed-step plant/controller |
| src/Hil.Core/VirtualTestSuite.cs | Seven independent tests and CSV serializer |
| src/Hil.Desktop/Hil.Desktop.csproj | Windows WPF application referencing Core |
| src/Hil.Desktop/App.xaml | Application startup |
| src/Hil.Desktop/App.xaml.cs | Application class |
| src/Hil.Desktop/MainWindow.xaml | Menu, toolbar, project tree, tabs and result grid |
| src/Hil.Desktop/MainWindow.xaml.cs | Window initialization and view model disposal |
| src/Hil.Desktop/WorkbenchViewModel.cs | Bindings, commands, timer, sample buffers and test results |
| tests/Hil.SmokeTests/Hil.SmokeTests.csproj | Cross-platform console executable referencing Core |
| tests/Hil.SmokeTests/Program.cs | Test execution, evidence output, exit code |
| docs/ | User guide, architecture, test catalog and roadmap |

## Simulation algorithm
The plant uses SI units internally. Default initial values are ego speed 22.22 m/s, lead speed 13.89 m/s, gap 40 m and target speed 22.22 m/s. Each simulation step advances virtual time by 0.02 s.

- Relative speed = ego speed minus lead speed.
- Desired gap = 3 m + 1.5 s times ego speed.
- ACC acceleration = minimum of the speed and gap control terms, clamped to -3 to +2 m/s².
- With valid radar and positive closing speed, TTC below 1.5 s triggers the illustrative -6 m/s² AEB command.
- With invalid radar, the illustrative acceleration request is zero.
- The plant integrates speed and gap, clamping both at zero. It has no collision dynamics, actuator delays, realistic sensor physics or physical output.

These are project-specific educational constants, not regulatory requirements or production calibrations. The desktop timer nominally ticks every 100 ms, executing five 20 ms simulation steps per tick. Windows timer jitter means wall-clock time can differ from virtual time.

## Signal dictionary
| Signal | Unit | Direction in simulation |
|---|---|---|
| EgoSpeed | m/s (display km/h) | Plant output |
| LeadSpeed | m/s (display km/h) | Scenario input |
| Gap | m | Plant output |
| Accel | m/s² | Controller request |
| RadarValid | Boolean | Scenario input |
| SetSpeed | m/s | Controller parameter |
| Time | s | Virtual clock |
| Mode | Text | Controller state |

Configuration validation applies when Reset(config) is called: speeds 0–60 m/s, gap 0–10000 m, all finite. Public runtime properties are not fully validated at every write; hardening is needed before external API exposure.

## Development workflow
Create a feature branch from main, add or update tests, build both projects and run the console tests. Open a pull request targeting main. Review the diff and successful CI before merging. Coordinate with other contributors; avoid force pushes and parallel edits to the same file. CI does not validate hardware or visual fidelity.

## Planned extensions
1. Define versioned project and signal registry schemas; persisted configuration and mapping editor.
2. Improve WPF ribbon and dockable panes; connect trend traces and CSV export commands.
3. Introduce target abstraction and deterministic virtual scheduler, then reusable automation steps and traceable requirements.
4. Add DBC import, virtual CAN adapter, logging, diagnostics and FMI model integration.
5. Implement a separate measured real-time target and validated hardware adapters only after safety gates.
