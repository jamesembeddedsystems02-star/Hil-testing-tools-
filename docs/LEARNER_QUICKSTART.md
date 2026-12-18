# First-run HIL learner lab — Global Scalar Engineering Workbench

This is an independent, virtual-only training workbench. No physical ECU wiring, licensed dSPACE product, production safety qualification or hard real-time claim. The examples teach transferable workflow concepts, not proprietary file or menu compatibility.

## 1. Start and build (ConfigurationDesk concept)
1. Extract the complete portable ZIP to a local folder. Open Run-HIL.bat. No administrator installation or .NET SDK required.
2. Start from the supplied example project; select Configuration > Home > Build real-time application.
3. Check the build log and Conflicts Viewer. The default ACC_VirtualBench.rta is a virtual application, not a hardware executable.
4. With the platform stopped, inspect the signal chain and I/O mappings. For a deliberate negative exercise, change an incompatible resource; validation must reject the build. Restore it and rebuild. Do not change the only copy of your training project.
Checkpoint: current application built and loaded; stale/invalid configuration blocks execution.

## 2. Communication and scenario (Bus Manager / ModelDesk concepts)
Open Bus Manager; inspect RADAR, ESP and ACC messages and mappings. Open Scenario, choose Manual follow (default), then Home > Download. Review initial speed and gap, choose Lead vehicle brakes, then Download & start.
Checkpoint: shared virtual time advances; message monitor shows frames. In Bus Manager or the Bus Navigator, suppress RDR_Object; ACC changes to Radar unavailable after timeout. Restore the message and reset the scenario before the next lesson. LIN is metadata preview, not an executable LIN network.

## 3. Measurement and visualization (ControlDesk / MotionDesk concepts)
In Measurement choose variables Plant/EgoSpeed, Environment/Gap and ACC/Mode. Use a plot instrument and numerical instruments, start the platform and change the working-page TimeGap parameter; compare the response. Return to reference calibration for the next lesson. Configure a recording trigger (for example Gap < 30 m, rising edge), pre-trigger and duration; start recording before the condition becomes true. Export a completed recording to CSV or MF4 and inspect the viewer cursor. In Motion choose the pedestrian crossing scenario and confirm motion and radar target change on the same virtual platform. Record/stop/play back an animation; playback is not a real bench replay.
Checkpoint: instrument values follow the same model time; a recording is present in the data pool, and playback has actual model frames.

## 4. AutomationDesk-style lesson — controlled TTC stimulus
Use the supplied default application and reference calibration; stop the platform and build/load the current configuration. Select Automation > Project > Templates > Controlled AEB lab. It creates three distinct sequences and corresponding Scenario entries. Select each sequence in the tree, then Automation > Home > Execute offline. Open its block results and event/band plots. Do not force a PASS by changing limits.

The modeled lead starts at the same speed as ego and its speed steps to zero at 0.10 virtual seconds; this is a synthetic stimulus, not a physically realistic lead maneuver. The TTC threshold is 1.5 s and allowed response is 0.22 s. Expected reference evidence (approximate at default settings):
| Speed | TTC at trigger | Minimum gap | Expected verdict |
|---|---:|---:|---|
| 20 km/h | 1.394 s | 2.354 m | PASS |
| 40 km/h | 1.365 s | 2.373 m | PASS |
| 50 km/h | 1.359 s | 1.932 m | PASS |
Trigger and AEB activation are sampled at 0.12 s, in the same 20 ms raster; this is not a measured physical reaction time. No collision is expected.
For contrast, create AEB regression example. That original stationary-target example may report Failed because nominal ACC braking prevents an emergency trigger; inspect the actual evidence rather than changing the limits. The full virtual safety report remains blocked by these nominal reaction cases.

## 5. Save, report and review
Use Generate report or PDF report in Automation after running current sequences. Save the project (.gshil), reopen it and rerun the exercises; historical test verdicts are not a substitute for a current run. Review results.csv for software regression evidence and safety-evidence.json for separate virtual acceptance. NOT QUALIFIED means production safety use is not approved.

## If something does not work
- A stale build: stop, repair conflicts, Build and load, then retry.
- No recording: verify channel selection, trigger edge and armed state.
- No AEB trigger: confirm the controlled template, default reference calibration and unchanged scenario; report a missing trigger rather than marking PASS.
- Modified results are stale: execute again and generate a new report.
- Use Help from the repository or the included USER_GUIDE.md for detailed controls and other labs.

## Release deployment evidence
For releases with `portable-startup-evidence.json`, verify the ZIP SHA-256 matches the checksum and evidence. The release gate compares every archived file with staging, extracts to a fresh path with spaces and runs the published executable through normal WPF startup, eight workspaces, default virtual build/start/stop, project save/reopen and normal close. This is a bounded automated deployment check on a Windows CI runner, not a manual user test or verification on every supported Windows version. The separate safety report still determines virtual acceptance.

## Compare real-vehicle-like longitudinal response (grip lab)
1. From Scenario select Grip lab - dry road, inspect Parameter set > Longitudinal dynamics, then Download & start after building the application. Repeat with Grip lab - low grip; both use the same initial speeds and gap.
2. In Measurement select `Plant/EgoSpeed`, `Environment/Gap`, `ACC/AccelRequest`, `Plant/EgoAccel`, `Vehicle/Input/RoadFriction`, `ACC/AebActive`, `Simulation/Collision` and `Simulation/ImpactSpeed`. Plot request and actual acceleration together. Record separate runs; a slower actuator and low grip reduce available deceleration.
3. Start from a new/reset scenario. While running, change RoadFriction or Brake in the Chassis layout and observe real plant speed change in this mode. Positive ACC demand does not override the manual brake pedal. Scenario reset restores initial grip. Legacy scenarios keep the original direct-command plant.
4. Compare clearance and collision, not just AEB-active flag. AEB may command braking but cannot guarantee avoidance. Full model limitations and validation coverage are in SIMULATION_FIDELITY_REVIEW.md. These synthetic labs are not real vehicle stopping-distance predictions.
