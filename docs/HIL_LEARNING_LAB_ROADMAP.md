# dSPACE-style HIL Learning Lab — gap closure and phased delivery

Independent Global Scalar educational workbench. **dSPACE-inspired, not affiliated with dSPACE.** Baseline: main 8b4cd398e385c3d0fd43ee6afc271f6d583234a7, Build 43 release workflow passed. This document supersedes older gap descriptions where they disagree with current code. The objective is transferable engineering workflow, not vendor binary compatibility, certification or production ECU validation.

## Reference and review method

Use the published training objectives and product workflows, with release/version evidence where available. Do not claim a menu-for-menu match without licensed reference-system review. Record source/version, workflow, actual behavior, test ID, screenshot/evidence and remaining limitations for every milestone. References:
- [Real-Time Systems](https://www.dspace.com/en/pub/home/support/suptrain/real-time-systems.cfm) — task management, timing, interrupts and model deployment.
- [ConfigurationDesk](https://www.dspace.com/en/pub/home/support/suptrain/cfdesk.cfm) — model ports, hardware topology, I/O functions and buses.
- [ControlDesk](https://www.dspace.com/en/pub/home/products/sw/experimentandvisualization/controldesk.cfm) — experiment, measurement, calibration and diagnostics.
- [Bus Manager Basic](https://www.dspace.com/en/ltd/home/support/suptrain/bus_systems/bus-manager.cfm) — communication matrices, restbus and workflow.
- [AutomationDesk](https://www.dspace.com/en/pub/home/support/suptrain/test_automation/adesk.cfm) — XIL MAPort access, stimulation, capture and evaluation.
- [SCALEXIO HIL System](https://www.dspace.com/en/pub/home/support/suptrain/scalexio_system.cfm) — system configuration, I/O and mapping.
- [ASM OpenX](https://www.dspace.com/en/ltd/home/products/sw/automotive_simulation_models/produkte_asm/asm-openx.cfm) and [AURELION training](https://www.dspace.com/en/pub/home/support/suptrain/aurelion.cfm) — roads, scenarios and sensor-realistic visualization concepts.

Effort is an engineering estimate (S: 1–3, M: 4–10, L: 11–25, XL: >25 engineer-days); not a delivery commitment. Existing GitHub issues are reused, not duplicated. New requirements below are backlog IDs, not completed tests. Status distinguishes implemented core, partial and gap.

## Gap closure matrix

| ID / phase / baseline | Learning objective and proposed module | Effort / dependency | Demo, verification and documentation | Exit acceptance |
|---|---|---|---|---|
| LL-01 / P1 / Partial (#30) | Deterministic target lifecycle; task scheduling, period, offset, start delay, deadline, overrun and CPU load; separate simulated timing lab from plant cadence. | L / Bench, VirtualTaskSchedule | Nominal and overloaded 1/10/20 ms lab; TIMING-LAB-001..003; GUI self-check; timing lab guide. | Deterministic results, exact releases, detectable deadline misses, invalid input rejection; later execute actual model callbacks at defined rates with no changed 20 ms ACC baseline. |
| LL-02 / P1 / Partial (#81, #32) | Configure virtual rack, typed AI/AO/DI/DO/PWM/encoder channels, pin wiring, scaling, range, safe state, signal conditioning and modeled loads. | L / compiled application, variable registry | Analog sensor to model and digital actuator return; conflict, conversion, open/short and saturation cases; I/O lab. | Build maps named channels; changes require rebuild; input/output routing and faults change observable plant response, not just UI. |
| LL-03 / P2 / Partial (#83, #24, #25, #26, #78) | CAN/CAN FD and LIN restbus, DBC/LDF/ARXML subset, start values, event sends, multiple networks, load/error/timing, monitor/replay; conceptual FlexRay and SOME/IP. | XL / LL-01, LL-02 | Multi-bus chassis/BMS demo; golden-frame encoding, schedule, timeout, malformed file, replay and error tests; matrix guide. | Independent decoding and trace agreement, channel isolation and explicit unsupported-format errors; distinguish simulated bus from real arbitration/electrical behavior. |
| LL-04 / P2 / Partial (#28) | ECU request/response/closed-loop wrapper, ISO-TP/UDS, DIDs, DTCs, sessions, reset and simulated security access, mock flashing. | XL / LL-03, LL-09 | Synthetic BMS/ECM/ADAS diagnostic sessions and fault-to-DTC; positive/negative response, timeout and recovery tests; diagnostics guide. | Byte-level exchange on virtual transport, stateful fault memory, deterministic negative responses; no real ECU unlock/flash in virtual lab. |
| LL-05 / P2 / Partial (#27, #28, #26, #73, #77, #79) | A2L subset, virtual XCP DAQ/calibration (CCP historical comparison), units, working/reference pages, curves/maps, CDF, mixed measurement export and archive reopening. | XL / LL-01, LL-03, LL-04 | Measure speed and tune gap; independent A2L/MDF checks, value round trip and trigger precision; measurement/calibration labs. | DAQ/event rates, read/write limits, data-set provenance, stable time/channel identity, reproducible export; protocol subset documented. |
| LL-06 / P2–3 / Partial (#29, #31) | Model interfaces; FMI 2/3 co-simulation, model-to-target mapping, MIL/SIL/PIL/HIL differences, educational code-generation flow. | XL / LL-01, LL-02 | Known open FMU fixture, reference outputs and explicit unsupported-platform failure; model workflow guide. | Safe fixture loading and deterministic stepping, consistent typed ports; PIL and physical HIL remain conceptual until qualified backend. |
| LL-07 / P1–3 / Partial (#33, #77, #78, #79) | Transferable Configuration, Measurement, Automation, Scenario, Motion and Bus Manager workspaces, experiment and platform selection, signal editor, plot triggers, layout management. | XL / LL-01–05 | Versioned menu/action inventory, learner walkthrough, keyboard/dialog/resize, save/reopen and screenshot checks; UI comparison guide. | Each advertised action works end-to-end; visible validation, errors, reset and persistence; no copied assets or unsupported controls. |
| LL-08 / P1–3 / Partial (#82, #80, #32) | Shared online target and XIL-inspired access, abort/cleanup, structured reusable test blocks, signal assertions, scripts, requirements and evidence. | XL / LL-01, LL-02 | Same radar-loss test live and offline; verdict/timestamps, abort and cleanup, stale-build rejection; Automation lab. | Same compiled routes and target state for live test and measurement, reproducible reports with requirement IDs and commit/build fingerprints. |
| LL-09 / P1–2 / Partial (#32) | Virtual fault insertion unit: open/short-to-ground/source, intermittent, sensor, power, timing and bus faults; safe restore. | L / LL-02, LL-03 | Fault library and timed sequences with detection/recovery; negative/overlap/reset tests; virtual FIU lab. | Observable electrical-model values and diagnostic response, bounded fault state, cleanup on reset/abort; never energize real hardware. |
| LL-10 / P3 / Gap | Multi-target clock alignment, synchronization, timestamp provenance, latency, sampling accuracy and deterministic transport delay. | L / LL-01, LL-03, LL-08 | Two virtual clocks with offset/drift, aligned capture; drift/latency/reset cases; synchronization lab. | Known injected drift recovered within defined tolerance; no claim of hardware clock accuracy. |
| LL-11 / P2–4 / Partial | Standards literacy: ASAM XIL, MCD-1 XCP, MCD-2 MC A2L, MCD-2 D ODX, MDF (MF4), CDF, DBC, ASC, UDS; ISO 26262 and ASPICE traceability concepts. | L / LL-03–05, LL-08 | Annotated fixtures, requirements-to-test-to-evidence example, invalid format tests and standards scope table. | All supported subsets and limitations documented; independent readers where possible; no conformance or safety certification claim. |
| LL-12 / P1–4 / Partial | Virtual rack, reviewed pinout concept, I/O mapping, bench commissioning, interlocks, multi-ECU ICE/EV profiles and closed loop. | XL / LL-02–04, LL-09 | Virtual ADAS, BMS, ECM, ABS capstones; staged commissioning and safe-off simulation; lab setup guide. | Signal chain controls the modeled ECU/plant, recorded commissioning checklist, separate ICE/EV profiles, repeatable evidence. |
| LL-13 / P4 / Partial | Guided lessons, quizzes, skill checks, capstones and comparison to public dSPACE course topics. | L / preceding labs | Learner path with expected values and checkpoints; instructor review and fresh-user UI exercise; training guide. | Every module has objective, demo, test, document and scored success checks; no vendor certification equivalence. |
| LL-14 / All / Partial | Legal/safety boundaries, open standards, license provenance, explicit virtual-only operation. | M / all | License and disclaimer review, reject unconfigured backend, safe-state/failure checks; hardware roadmap. | No proprietary vendor content, default offline, optional future hardware segregated and gated by qualified engineering review. |

## Prioritized roadmap

1. **P1 foundational:** LL-01 timing/lifecycle (first slice: interactive timing lab), LL-02 compiled I/O and virtual rack, LL-08 live automation (#82), LL-09 virtual pin fault integration, LL-07 trigger/experiment improvements, LL-12 first closed-loop ADAS exercise. Gate: configure/build/run/measure/inject/test/export within one application and one clock. Do not change the validated 20 ms plant until regression baselines and scheduler integration tests are established.
2. **P2 standards/protocols:** LL-03 multi-channel CAN FD/LIN and communication-matrix import; LL-04 simulated ISO-TP/UDS/DTC/DID; LL-05 XCP/A2L/CDF and mixed MDF evidence; LL-06 safe FMI subset; LL-11 standards fixtures. Gate: independent codec checks, replay and deterministic fault-response scenario tests.
3. **P3 advanced learning:** LL-10 synchronization; LL-06/LL-07 scenario roads, OpenDRIVE/OpenSCENARIO, sensor-realistic concepts; richer plots, signal-based test libraries, automation/debugging, calibration tables. Gate: end-to-end model/ECU scenario, synchronized evidence, traceability and repeatable verdicts.
4. **P4 lab/training:** LL-12 realistic multi-ECU virtual bench profiles, commissioning exercises; LL-13 full guided lessons, quizzes and capstones; LL-11 process education. Gate: novice learner completes each lab with objective, demo, expected result, automated check and documentation.

## Proposed module boundaries

- Hil.Core: current Bench/Simulation/VariableRegistry remain authoritative; introduce target lifecycle and independent scheduler abstractions incrementally. VirtualTimingLab is an isolated event-driven timing teaching model (not plant scheduler).
- I/O and fault layer: typed channels and immutable compiled routes; virtual backend with simulated conditioning and failure states. Model input/output adapters enforce limits.
- Network layer: multiple named network instances, deterministic transport/clock, matrix import adapters and trace; protocol services operate on virtual transport.
- Diagnostic/calibration layer: virtual ECU state machines, XCP DAQ, data dictionaries and working/reference pages; no arbitrary native binaries or real hardware by default.
- Desktop: shared platform, configuration/build, measurement, automation, scenario and visualization workspaces; no duplicated authoritative online model.
- Evidence: requirement/test links, capture metadata, report fingerprints, test results and versioned sample projects. Native archive, interchange export and UI evidence distinguished.

## What cannot truly be replicated

| Actual system | Educational abstraction |
|---|---|
| SCALEXIO dedicated hard real-time CPU, FPGA and deterministic I/O | Virtual timestamps, simulated execution costs, configured sampling and modeled I/O; no hardware latency guarantee. |
| Physical FIU, voltage/current conditioning and loads | Numerical fault state and safe-state simulation; no real shorting, load driving or hardware validation. |
| Real ECU firmware, HSM, bootloader and UDS security algorithm | Synthetic ECU state machines, training-only security and mock flash transaction; no OEM secret or production flash. |
| Commercial ASM models and AURELION sensor rendering | Simplified open road/traffic models, geometric sensor approximations and clearly labeled visualizations. |
| Proprietary file formats, vendor APIs, RTI code generator or exact UI | Native .gshil and documented open-standard subsets, XIL-inspired contracts, independently styled workspaces. |
| Physical HIL, PIL, synchronized multiple real targets and certified timing | Virtual exercises, modeled clock alignment and conceptual lab documentation; real bench integration requires separate safety gates. |
| dSPACE training certificate / ISO 26262 certification | Internal learning objectives and checks, no vendor or safety certification. |

## Release discipline

Use a branch and PR for each bounded vertical slice; update issue criteria and docs; require virtual tests and Windows UI smoke checks before merge; only close issues when their full acceptance scope is met. Publish a new build marker only after validated merge and verify downloadable asset/hash. Do not label planned features as implemented.

### LL-02 / LL-09 implementation slice

The virtual rack now has compiled non-CAN routes, bounded analog/digital/PWM values, opt-in input stimulus and modeled open/short faults. See [Lab 02](LEARNING_LAB_VIRTUAL_IO.md). Full load dynamics, encoder/FPGA, custom conditioning and shared live automation remain outstanding. Evidence: IO-LAB-001..003 and Configuration UI smoke.

### LL-08 shared-platform execution slice

[Lab 03](LEARNING_LAB_LIVE_AUTOMATION.md) adds online execution on the existing virtual Bench, explicit scenario reset, independent Measurement and Automation capture, cooperative UI pacing, abort and separate historical reporting. Full XIL API, intervention provenance and timing guarantees remain outside this slice. Evidence: AUT-LIVE-001..003 and Windows GUI smoke.

### LL-05 / LL-07 independent display acquisition slice

[Lab 04](LEARNING_LAB_PLOT_TRIGGER.md) adds a configurable display trigger, 20/100/500 ms storage raster, pre-trigger, single-shot and repeat hold, without touching the recorder. Actual independent target task rates remain tracked in #30. Evidence: PLOT-TRIG-001..003 and Windows TC-MEAS-07.
