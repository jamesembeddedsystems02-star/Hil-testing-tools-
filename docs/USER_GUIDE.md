# Global Scalar HIL Testing Setup — User Guide

## 1. Purpose and scope
This is an independent dSPACE-inspired Windows engineering workbench for learning virtual ECU testing. It is not an official dSPACE product or a replacement for SCALEXIO. The current version is a software simulation containing an educational ACC/AEB controller and simplified longitudinal vehicle plant. There is no physical ECU connection.

## 2. Installation on Windows
For ordinary users, download the latest Global-Scalar-HIL-Testing-Setup-win-x64.zip from [GitHub Releases](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/releases), extract the complete archive and double-click Run-HIL.bat or Hil.Desktop.exe. The portable package requires no separate SDK or Git on supported Windows x64. Earlier builds may retain the previous name.

### Developer installation
Install the .NET 10 SDK (not just the runtime) from https://dotnet.microsoft.com/download/dotnet/10.0 and Git from https://git-scm.com/download/win. Open PowerShell:

```powershell
dotnet --list-sdks
git clone https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-.git
cd Hil-testing-tools-
dotnet build src/Hil.Desktop/Hil.Desktop.csproj -c Release
dotnet run --project src/Hil.Desktop/Hil.Desktop.csproj
```

If you downloaded the repository ZIP instead, extract it and open PowerShell in the folder containing README.md and src. If already cloned, update with `git switch main` then `git pull --ff-only` (commit or stash your own work first). No external hardware or proprietary software is required.

## 3. Interface tour
The current window contains Project and Simulation menus, Run/Stop/Reset buttons, a resizable Project Explorer, four workspace tabs and a status bar. The tree is a visual overview; select the tabs to navigate.

| Area | Current function | Comparable workflow |
|---|---|---|
| Configuration | Read-only target description and nominal virtual step | ConfigurationDesk |
| Measurement | Ego speed, lead distance, acceleration, speed bar and recent samples | ControlDesk |
| Scenario | Lead speed slider (0–140 km/h) and radar validity checkbox | ModelDesk-style parameterization |
| Automation | Run the independent test suite and inspect results | AutomationDesk |
| Status bar | Current model mode and virtual-only warning | Experiment status |

Live trend buffers and an export command exist in the view model but are not yet wired into the current XAML interface. There is no graphical signal mapping, oscilloscope, hardware deployment or editable sequence designer in this revision.

## 4. First experiment: ACC following
1. Select Reset. Initial ego speed is about 80 km/h, lead speed 50 km/h and distance 40 m.
2. Open Measurement and click Run. Observe the ego speed, gap and acceleration.
3. Open Scenario and change the lead speed. Return to Measurement to observe the response.
4. Click Stop to freeze the simulation. Run resumes from the current state. Reset restores initial parameters and clears measurement history.
5. Record what you observed and compare it with the simplified controller equations in DEVELOPER_GUIDE.md.

## 5. Radar failure and recovery
With the virtual simulation running, clear Radar valid in Scenario. After the next update, the model reports Radar unavailable and commands zero acceleration. Enable Radar valid to restore controller operation; the model can return to ACC or AEB depending on its current state. This is an input-validity demonstration, not an electrical fault, an OEM fail-safe strategy or a DTC test.

## 6. Automated verification
Open Automation and select Run independent test. Inspect the seven result rows and their evidence. Each test creates its own simulation; changing the live scenario does not affect the test suite.

For repeatable execution and CSV export, run this from the repository root:

```powershell
dotnet run --project tests/Hil.SmokeTests/Hil.SmokeTests.csproj -c Release -- results.csv
$LASTEXITCODE
```

Exit code 0 means all model tests passed. Exit code 1 means at least one failed. Open results.csv in Excel or a text editor. For the test catalog see TEST_CATALOG.md.

## 7. Troubleshooting

| Symptom | Check |
|---|---|
| dotnet not recognized | Install SDK; reopen PowerShell |
| NETSDK1045 | Confirm a 10.0 SDK is listed |
| Project file not found | Run commands from repository root |
| Window does not open | Run dotnet build, inspect errors; ensure Windows |
| Values remain unchanged | Click Run and check the selected tab |
| Expected UI differs from docs | Pull latest main; report commit SHA and screenshot |

Use `git rev-parse --short HEAD` and copy the build error when reporting a problem. A Windows VM may run the GUI, but VM or desktop timing is not evidence of deterministic real-time behavior.

## 8. Safety and current limitations
Do not connect ECU pins, power supplies, actuators or fault injection relays to this starter. It has no physical I/O drivers, hard real-time guarantees, ECU diagnostics, signal electrical protection or independent emergency stop. It cannot validate a production ADAS ECU or support road testing. See HARDWARE_ROADMAP.md for future gates.
