# Global Scalar HIL Testing Setup

Independent dSPACE-inspired C#/.NET 10 WPF engineering workbench for virtual ADAS training and future validated physical ECU testing. Not affiliated with dSPACE.

## Run without installing development tools (Windows x64)

Download the latest **Global-Scalar-HIL-Testing-Setup-win-x64.zip** from [Releases](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/releases). Extract the entire ZIP and double-click `Run-HIL.bat` or `Hil.Desktop.exe`. The portable package is self-contained, unsigned, and requires no separate .NET SDK or Git on supported Windows x64. A release appears only after the packaging workflow succeeds; see [Actions](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/actions) for build status.

## Developer quick start (Windows)

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and Git, then run in PowerShell:

```powershell
git clone https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-.git
cd Hil-testing-tools-
dotnet run --project src/Hil.Desktop/Hil.Desktop.csproj
dotnet run --project tests/Hil.SmokeTests/Hil.SmokeTests.csproj -- results.csv
```

## Documentation

- [User guide](docs/USER_GUIDE.md) — installation, interface tour, experiments and troubleshooting.
- [Developer guide](docs/DEVELOPER_GUIDE.md) — architecture diagram, file inventory, signal dictionary and simulation equations.
- [Test catalog](docs/TEST_CATALOG.md) — automated model tests, expected outcomes and evidence.
- [Hardware roadmap](docs/HARDWARE_ROADMAP.md) — proposed architecture and safety/acceptance gates.
- [Virtual bench quick reference](docs/VIRTUAL_BENCH.md).
- [dSPACE interface reference and roadmap](docs/DSPACE_UI_REFERENCE.md).
- [Integrated workspace guide](docs/INTEGRATED_WORKSPACES.md).
- [Live 3D motion workspace](docs/MOTION_VIEW.md).

## Current functionality

- Integrated launcher and six workspaces: Configuration, Measurement, Automation, Scenario, Motion (live 3D highway), Bus Manager (read-only virtual signal catalog).
- Resizable side panels, command toolbar and context-sensitive menus.
- Educational ACC/AEB longitudinal simulation and virtual radar validity control.
- Ten independent regression tests and console CSV reporting.
- Windows build and test workflow; last verified source merge 931d0d1 passed CI.
- Live speed and gap trends plus GUI CSV test-report export.

No physical I/O, CAN drivers, hard real-time target, actual dSPACE project compatibility, full graphical mapping or graphical test editor is implemented. Do not use the model for production ECU validation or road testing.

## Repository layout

- `src/Hil.Core`: simulation and test library.
- `src/Hil.Desktop`: Windows WPF application.
- `tests/Hil.SmokeTests`: console test runner.
- `docs`: documentation.
- `.github/workflows`: automated Windows build and regression tests.
