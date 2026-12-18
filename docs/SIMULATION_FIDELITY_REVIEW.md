# Simulation fidelity review — Build 58 candidate

Scope: software-only representative engineering and learning model. Source baseline Build 57 (e45bcb9b9407a80e0e4ac3018a0791654e7bfd1e). This does not establish prediction accuracy for any vehicle, production safety approval, NCAP compliance, ECU protocol validation or real-time hardware validation.

## Reviewed behavior and disposition

| Subsystem | Existing behavior / finding | Candidate improvement or remaining limitation |
|---|---|---|
| Clock and longitudinal plant | Deterministic fixed 20 ms raster; controller command was treated as acceleration; standstill could report negative acceleration | Opt-in bounded net-acceleration actuator; requested versus applied channels; integrate exact stop within step; legacy reference profile remains available |
| Road and braking | Road grip and pedal only affected observer flags | Grip caps acceleration magnitude at μg; first-order actuator lag; brake pedal overrides ACC propulsion; runtime grip changes and reset supported. No load transfer, slip curve, wheel torque, grade, drag or hydraulic ABS |
| ACC/AEB | Proportional speed and gap controller, TTC threshold; nominal ACC can prevent emergency-trigger test | Preserve reference calibration and failed reference AEB acceptance. Add paired dry/low-grip stop; track actual contact vs command |
| Lead and traffic | Lead speed ramp/step, scripted cars and pedestrians on straight coordinate frame | Full nominal rectangular ego footprint; adjacent and true-clear negative controls; no full 2D heading/steering, curved road or crash physics |
| Radar | Geometric nearest in-path target, perfect truth, CAN health/timeout | Acquire nearest target at reset; forward only; out-of-range TTC sentinel; separate geometric TargetDetected from sensor health. No FOV/occlusion/noise/latency/tracking; distance and speed are truth approximations |
| Vehicle ECU domains | 24 synthetic observers with individual injection, common supply/ignition, BMS SOC integration, thermal states | Existing regressions preserved. Vehicle brake/grip now connect to optional plant. Actual engine/EV torque, BMS protection, EPS/ESC/ABS interventions and network ECU feedback are not closed-loop vehicle models |
| Virtual electrical rack / power | Simulated analog/digital routing, fault injection, supply ramps and local diagnostic monitor | Existing tests retained; actual electrical loads, switch contact behavior, fault impedance, hardware interfaces not established |
| Virtual CAN/restbus | DBC codec, periodic/triggered behavior, mapping, alive counters and radar timeout | Existing regressions preserved; no physical arbitration latency, network timing measurement, actual ECU traffic; LIN remains preview |
| Motion visualization | Road-fixed scenery, actor movement, shared virtual time, replay | Existing motion tests retained. It is not a sensor renderer, road dynamics engine or crash simulator |
| Automation, measurement and recording | Offline/live sequences, evaluation and reports; plots/CSV/MF4 on sampled virtual signals | New variables use existing registry and report paths; full scenario executions exercise same platform. No independent measured reference traces yet |

## Model and limits
The optional scenario Dynamics record stores initial friction μ (0.05–1) and actuator time constant τ (0.02–2 s). Null preserves the legacy reference plant. Every step, available net acceleration is bounded by ±μ×9.81 m/s²; the request is limited then filtered with alpha = 1−exp(−0.02/τ), then clamped at current grip. Manual brake demand is −9.81×pedal/100; the more restrictive acceleration demand wins when brake is pressed. No accelerator override. This is a scalar approximation, not a calibrated tire or brake model. Speed is nonnegative; acceleration at a stop reflects the velocity change over the last tick. Contact is latched using rectangular swept overlap; impact indication is longitudinal relative speed approximation (not total impact severity). Post-contact behavior remains schematic.

## Acceptance checks
- SIM-GRIP-001: independent analytic constant-deceleration distance bound (v²/(2μg)), bounded deceleration, lag, stop and negative controls.
- SIM-GRIP-002: identical stopped-lead scenario, dry no collision, low grip collision despite AEB; keep failure honest.
- SIM-GRIP-003: live friction drop, driver brake priority and reset.
- SIM-GRIP-004: no phantom reverse progress while held at standstill.
- SIM-GRIP-005: scenario/project persistence and rejection of invalid parameter settings.
- SIM-FOOTPRINT-001: side/rear overlap vs clear and adjacent controls. The prior -6 m car was not fully clear under corrected vehicle geometry; old regression now uses -9 m as the negative control and new test explicitly requires -6 m contact.
- SIM-RADAR-001: initial target and healthy-but-out-of-range detection.
- SIM-ALL-SCENARIOS: every supplied scenario executed twice at its full duration with deterministic samples, nonnegative speed/gap, monotonic travel, fixed time, acceleration consistency outside impact and collision latch. Expected collisions explicitly checked, not counted as test failure when intended.
- SIM-GRIP-UI: actual editor controls, invalid grip refusal, download and plant bound.
- Existing Build 57 stable IDs, package startup and independent A2L/MDF4 checks remain gated.

Reference for scenario categories, not a conformance claim: Euro NCAP Assisted Driving Test and Assessment Protocol v2.1 (2024), https://cdn.euroncap.com/cars/assets/euro_ncap_ad_test_and_assessment_protocol_v21_b8ba5750ef.pdf and VRU protocol v4.5 (2023), https://www.euroncap.com/media/79884/euro-ncap-aeb-lss-vru-test-protocol-v45.pdf. Actual protocol test tolerances, target positioning, environmental conditions, tires and instrumentation are outside the virtual lab.

## Next fidelity work
Issue #168: vehicle-specific physical parameterization, lateral closed-loop dynamics, sensor timing and noise, actuator/ECU feedback, reference measured traces and independent validation. #159/#160 remain separate safety acceptance and qualification requirements.
