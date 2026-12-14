# Global Scalar HIL Testing Setup

Independent dSPACE-inspired C#/.NET 10 WPF engineering workbench for learning virtual ADAS/ECU testing. It reproduces the HIL toolchain workflow — configuration, bus simulation, scenario parameterization, measurement and calibration, 3D animation and test automation — on a virtual platform. Not affiliated with dSPACE.

## Run without installing development tools (Windows x64)

Download the latest **Global-Scalar-HIL-Testing-Setup-win-x64.zip** from [Releases](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/releases). Extract the entire ZIP and double-click `Run-HIL.bat` or `Hil.Desktop.exe`. The portable package is self-contained, unsigned, and requires no separate .NET SDK or Git on supported Windows x64. A release appears only after the packaging workflow succeeds on `main`; see [Actions](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/actions) for build status.

## Developer quick start (Windows)

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and Git, then run in PowerShell:

```powershell
git clone https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-.git
cd Hil-testing-tools-
dotnet run --project src/Hil.Desktop/Hil.Desktop.csproj
dotnet run --project tests/Hil.SmokeTests/Hil.SmokeTests.csproj -- results.csv
dotnet run --project tests/Hil.UiSmoke/Hil.UiSmoke.csproj -- screenshots
```

`Hil.Core` and the virtual regression suite also build and run on Linux and macOS.

## Workspaces

| Workspace | Modelled on | What it does |
|---|---|---|
| Configuration | ConfigurationDesk | Project Manager, graphical signal chain (external device → function block → model port), hardware resource assignment, Properties Browser, Conflicts Viewer, build of the virtual real-time application |
| Measurement | ControlDesk | Project Manager, Variable Browser, several free-form layouts with Time Plotter, Display, Gauge, Slider, Check Button and Lamp, editable instrument properties, calibration working/reference page, data sets, recorder with start trigger, pre-trigger and auto-stop, MF4/CSV export, Measurement Data Pool with recording viewer and cursor |
| Automation | AutomationDesk | Sequences built from library blocks (Load scenario, Write, Ramp, Wait, Wait until, Check, Check while, Log, If/Else, Loop), offline execution, Result Browser, HTML report, JSON import/export |
| Scenario | ModelDesk | Parameter sets, lead-vehicle maneuver segments, traffic fellows, fault events, preview, download to the platform, online control |
| Motion | MotionDesk | Live 3D view with chase/driver/overhead observers; scenario traffic comes from the model, so radar, AEB and collision react to it; animation recording and offline playback |
| Bus Manager | ConfigurationDesk Bus Manager | DBC import, ECU/frame/signal browser, restbus at GenMsgCycleTime, signal mapping, RX timeout substitution, signal overrides, message switch-off, bus monitor, Vector ASC export |

Everything is saved in one project file (`.gshil`). Each workspace has a ribbon (File · Home · tool tabs), and the window has a quick access toolbar and a Message Viewer. Like the separate dSPACE applications, any tool can be opened in its own window.

## Documentation

- [User guide](docs/USER_GUIDE.md) — installation, workflow, workspaces, troubleshooting.
- [Developer guide](docs/DEVELOPER_GUIDE.md) — architecture, file inventory, signal dictionary, model equations.
- [Test catalog](docs/TEST_CATALOG.md) — curated test examples, how to generate the complete CSV, and the Windows GUI smoke test.
- [Gap review against dSPACE](docs/DSPACE_GAP_REVIEW.md) — what matches the real toolchain and what is still missing.
- [Hardware roadmap](docs/HARDWARE_ROADMAP.md) — proposed architecture and safety/acceptance gates.
- [dSPACE interface reference](docs/DSPACE_UI_REFERENCE.md), [integrated workspaces](docs/INTEGRATED_WORKSPACES.md), [Motion workspace](docs/MOTION_VIEW.md), [software parity acceptance](docs/SOFTWARE_PARITY_ACCEPTANCE.md).

## Limits

Virtual platform only: no physical I/O, CAN hardware drivers, hard real-time target or dSPACE file compatibility. The ACC/AEB controller and vehicle plant are educational models. Do not use them for production ECU validation or road testing.

## Repository layout

- `src/Hil.Core` — simulation, platform, scenarios, automation, bus (DBC/CAN/restbus), recorder/MF4, signal chain, project file, regression suite.
- `src/Hil.Desktop` — Windows WPF application (one view per workspace).
- `tests/Hil.SmokeTests` — console regression runner (cross-platform).
- `tests/Hil.UiSmoke` — Windows GUI smoke test with screenshots.
- `docs` — documentation.
- `.github/workflows` — Windows build, regression tests, GUI smoke test and portable package.
