# Practical HIL testing lab exercises

These are executable virtual training requirements, not vehicle safety acceptance requirements. They use the native workbench's educational ECU observers; they are not actual ECU firmware, physical I/O, ISO-TP, or OEM diagnostics.

## Setup and execution

1. Open a fresh default project (save your existing project first). In Configuration build/load the default application with the optional virtual power source disabled. Do not use a modified calibration or custom DBC for the reference run.
2. In Automation select **Project → Practical ECU labs**. Six recipes and six independent scenario fixtures are created. The existing default ADAS recipes are retained. Repeated creation assigns unique names; Save project persists the exact scenario links.
3. Select one recipe and **Execute** offline; the real virtual bench computes each signal and every Check produces a measured verdict. Inspect the Results Browser and trigger capture, then export HTML/PDF. For the shared bench choose **Run on platform** with the platform stopped; each recipe begins with an explicit scenario download that resets the experiment. Do not run against physical hardware.
4. Manual equivalent: in Scenario choose the corresponding fixture and Download, in Measurement bind the listed variables to instruments/recorder (20 ms raster), start the platform, change the input using a writable instrument, and observe the output. For sub-100-ms assertions use the automated virtual sequence, not a hand-timed mouse click.
5. Compare nominal, fault, recovery and restored signals. If a run aborts or has a setup error, reset the platform before a repeat. For a negative control duplicate a recipe and deliberately change one expected result (not the model). It must fail. A failed check is not a defect in the tool by itself: review requirement, stimulus, model, timing and setup.

## Lab matrix

| Recipe | Test stimulus | Expected checks and evidence |
|---|---|---|
| LAB_BMS_ChargeInterlock | Stationary, ignition off, charge plug on; inject/clear BMS fault, unplug, restore ignition | BMS wakes with charge plug, ECM stays off; OBC 7.2 kW and negative pack current, SOC increases; fault inhibits charging while OBC remains online, recovery restores charge; unplug removes charge. |
| LAB_ECM_ThrottleFault | Stationary, accelerator 20 → 60%; inject ECM fault, clear and restore pedal | Throttle 20 → 60%; injector command 3.2 → 7.6 ms; fault forces injection/throttle to zero without taking BMS offline; recovery restores commands. Illustrative values, not a physical injector pulse waveform. |
| LAB_ABS_LowGrip | Moving 40 km/h fixture, brake 80%; friction 0.9 → 0.2; inject/clear ABS fault; release brake | Pressure command 128 bar; ABS flag inactive on normal grip then active on low grip. Local fault disables ABS outputs, ESC online; recovery and brake release. No physical hydraulic loop or braking qualification. |
| LAB_BCM_Switches | Door and lamps on, local BCM fault, recovery then switches off | Door/headlamp outputs follow switches, fault suppresses outputs and sets cluster warning without taking cluster offline; recovery clears warning. |
| LAB_Gateway_Recovery | Synthetic load 15 → 85%; local gateway fault/clear; restore load | Forwarding/telemetry connectivity lost on gateway fault while telematics stays online; clearing restores forwarding and load. This is not actual CAN gateway forwarding or measured bus utilization. |
| LAB_Supply_Diagnostic | 13.5 → 8 V for 80+20 ms, restore; 17 V for 80+20 ms, restore | 80 ms: not confirmed; 100 ms: synthetic status 0x09; recovery 0x08 and ECU online. Under/over monitors separate; stored confirmation persists until reset or local diagnostic clear. The direct virtual supply input is used, not an electrical load or real ECU. |

Each recipe records the relevant input and output channels, at the virtual 20 ms raster. In the lab recorder the level-start condition intentionally starts immediately. Native report fingerprints identify the setup. Report evidence and captures belong to that run, not a hardware ECU.

## Existing ADAS practicals

Use the original sequences for ACC follow, lead braking, pedestrian/cut-in, radar sensor dropout versus missing CAN frame, calibration and the deliberately expected high-speed collision. The 100 km/h case is a model-limit demonstration, not a successful safety case. Under Automation → Project, **Controlled AEB lab** adds measurable trigger-positive 20/40/50 km/h scenarios. **AEB regression example** covers nominal following and the missing trigger must remain a failed reaction check; never relabel it a pass.

## Automated evidence

The regression suite runs each recipe after project roundtrip against a compiled virtual application in offline and shared-platform modes, checks finite changing captured channels and report generation, then changes one expectation and verifies FAIL. Windows GUI smoke adds the lab set twice, runs each initial recipe, checks unique links and reopens the project. Use exact commit CI artifacts for actual result counts.

For real HIL work, replace teaching limits with approved requirements, connect and verify a separately validated target, define safe power and fault injection procedures, calibrate instrumentation, and collect actual ECU/network evidence. This project has no physical target adapter or production qualification.
