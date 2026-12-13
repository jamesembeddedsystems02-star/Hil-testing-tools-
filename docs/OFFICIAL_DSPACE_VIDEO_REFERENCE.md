# Official dSPACE tutorial reference: independent workflow implementation

Reviewed: 2026-12-13. Reference entry:
https://www.dspace.com/en/pub/home/medien/videos.cfm?filterterms=term-133%2Cterm-181

This repository is an independent, software-only learning/test simulator. The linked dSPACE pages describe commercial tools and, where applicable, dedicated hardware. Do not copy their branding, copyrighted visuals, binaries or undocumented APIs, and do not claim product equivalence.

## Verified reference workflows and engineering backlog

| dSPACE reference (public page) | Publicly described workflow | Global Scalar work item / gap | Acceptance gate |
|---|---|---|---|
| [ConfigurationDesk getting started](https://www.dspace.com/en/pub/home/medien/videos/tutorials/configurationdesk_videos.cfm) | Project/application management, hardware topology, I/O functions, model interfaces, build/load | Virtual project -> topology -> canonical signal mapping -> validate -> build virtual application -> deploy | One malformed mapping blocks build; successful deploy yields immutable config revision/hash |
| [Bus Manager getting started](https://www.dspace.com/en/ltd/home/medien/videos/tutorials/tvideo_busmanager_gettingstart.cfm) | Configure bus communication for virtual/real-time platforms | DBC import and restbus exist; extend CAN FD, multiplexed signals, CAN trace/replay and mapping provenance | Deterministic TX/RX trace, period/timeout assertions, validated mapping |
| [ECU interfacing in ConfigurationDesk](https://www.dspace.com/en/pub/home/medien/videos/tutorials/tvideos_cfgdesk_ecuinterfacing.cfm) | Import interface data, configure platform access, map model, build and experiment in ControlDesk | Virtual I/O manifest & simulated ECU application; not actual bypass/EIC integration | Same mapped paths readable in ConfigurationDesk, ControlDesk and test scripts |
| [ControlDesk triggered measurements](https://www.dspace.com/en/pub/home/medien/videos/tutorials/measuring-platforms.cfm) | Measurement raster, time plotter, start and stop triggering | Pretrigger and timed stop implemented; add signal-based stop trigger with GUI and recorder integration | REC-010/011/012 and Windows smoke; CSV/MF4 accurately match trigger window |
| [ControlDesk electrical error simulation](https://www.dspace.com/en/pub/home/medien/videos/tutorials/electrical-error-simulation.cfm) | Configure and activate electrical error conditions through EESPort and hardware | Virtual faults only: message suppression, stale CAN signal, sensor invalid, wiring-fault abstractions | Fault onset/recovery stamped on virtual clock; no claim of actual electrical emulation |
| [AutomationDesk signal-based testing](https://www.dspace.com/en/pub/home/medien/videos/tutorials/tutorialaudsbt.cfm) | Define signal stimulus and tests using Signal Editor and signal-based library | Existing sequences, loops, ramps; extend reusable stimulus profiles and synchronized recording/verdicts | Given a sequence, reset/replay produces identical signal and verdict trace |

## ADAS ACC/AEB reference workflow

1. Create project `ACC_Radar_Loss` with `ACC-RAD-001` requirement.
2. Configure virtual radar CAN signal and timeout substitution; validate no duplicate or unbound ownership.
3. Set lead-braking scenario and virtual vehicle parameters.
4. Build and deploy model; preserve revision and settings.
5. Configure ControlDesk channels, start trigger and stop trigger, raster and pretrigger.
6. Baseline-run the reference scenario and archive recording.
7. Suppress radar message at a known virtual timestamp and observe ACC fallback.
8. Run AutomationDesk assertions for state transition, detection latency and recovery.
9. Export CSV/MF4, event journal, verdict report, configuration hash and test evidence.

## Status interpretation

- A source-link and design goal is not proof of implementation.
- A committed implementation is **unverified** until CI, regression and WPF smoke pass for that SHA.
- A WPF/software-only implementation is not proof of real-time hardware interoperability.
- The term "production-level" here means engineering quality for a virtual test application (validation, deterministic replay, error handling, traceability and repeatable builds), not certification or validated use on safety-critical hardware.

## Follow-on tasks from videos

Priority P0: finish and test triggered measurement with start + stop conditions.
Priority P0: cross-tool signal identity, trigger/fault event audit, reset and replay.
Priority P1: ConfigurationDesk virtual deployment manifest + build diagnostics.
Priority P1: Bus Manager frame recording/replay and CAN FD core.
Priority P1: AutomationDesk requirement links, signal stimulus editor and evidence.
Priority P2: virtual diagnostics, A2L/XCP-like training interface, XY/index plotters, advanced scenario authoring.

