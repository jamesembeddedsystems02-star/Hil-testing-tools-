# Shared virtual platform: implementation contract (next milestone)

Status: design and acceptance criteria only. No new runtime capability is claimed by this document.

## Current code audit (Build 37)

- `Bench.Step()` uses the order scenario update -> radar fault truth -> `VirtualCanBus.Process` -> `Simulation.Step` -> `Recorder.Capture` -> `Stepped` event.
- `VariableRegistry` is the shared model variable access point; Configuration, ControlDesk, AutomationDesk and Bus Manager must resolve the **same canonical variable path**.
- `Simulation.StepSeconds` is 20 ms virtual time. UI timers are not real-time schedulers.
- Recorder timestamps are taken from `Model.Current.Time`. CAN processing currently occurs before the model step; consumers must not mistake the frame time for the subsequent model state time.
- Physical I/O, real ECU execution and deterministic hard-real-time guarantees are out of scope.

## Next implementation slice: synchronized event journal

Introduce an immutable `PlatformEvent` record with:
- monotonically increasing sequence number;
- virtual timestamp (seconds), simulation step index and event phase;
- source workspace/subsystem, canonical signal path and optional old/new numeric values;
- event type (input write, parameter write, scenario transition, CAN TX/RX, fault start/end, model step, recorder trigger, automation verdict);
- optional frame ID, payload, diagnostic identifier and correlation ID.

Use a bounded ring buffer with configurable capacity. Reset must clear the journal and restart sequence numbering. Export events as UTF-8 CSV/JSON with invariant numeric formatting. A single platform clock must own timestamps; no workspace may use wall-clock timestamps for simulated events.

## Cross-workspace contract

1. **Configuration**: mapping changes validate the path, type, unit and direction before activation; rejected mappings cannot partially apply.
2. **Bus Manager**: CAN messages and decoded signals reference canonical variable paths; log frame direction and virtual timestamp.
3. **ControlDesk**: writes use `VariableRegistry.Write` and produce an event only after validation; recorder sample times are monotonic.
4. **AutomationDesk**: every stimulus and verdict links to a virtual-time event range; replaying a sequence after reset produces the same ordered event trace.
5. **ModelDesk/MotionDesk**: scenario transitions and model-derived object states are stamped from the platform clock; Motion playback cannot modify the live model.
6. **Persistence**: `.gshil` save/open preserves mappings, recorder settings and scenario definitions; journal itself is an optional export, not project configuration.

## Required automated acceptance tests (implement before claiming completion)

| ID | Check | Expected |
|---|---|---|
| INT-001 | Step 50 times after reset | 1.000 s virtual time; timestamps monotonic |
| INT-002 | Write calibrated parameter from variable port, run scenario, record | recorder reflects the same value and time as the variable registry |
| INT-003 | Map virtual CAN radar validity, suppress radar frame | timeout substitutes configured value, model observes it and journal captures event |
| INT-004 | Reject nonexistent or read-only mapping | clear error, no mutation of active mapping |
| INT-005 | Reset and replay same scenario and sequence | identical ordered virtual event values and timestamps |
| INT-006 | Save/open project with bus mapping, layout and automation | semantic equivalence after reopen |
| INT-007 | Inject radar loss while recording | ControlDesk, AutomationDesk, MotionDesk and report agree on fault onset |
| INT-008 | Export CSV and JSON journal | valid round-trip, stable ordering, correct escaping and units |
| INT-009 | Journal reaches capacity | oldest records evicted without unbounded growth |
| INT-010 | GUI smoke | start, stop, reset, mapping edits, recorder, report export and error paths produce no binding exceptions |

## Release gate

A change is **implemented-unverified** until its regression tests run. It is **verified** only when Windows build, model tests, UI smoke test, project save/reopen and negative-path tests pass. Record GitHub Actions URLs and the exact commit. Never describe this virtual bench as equivalent to a production dSPACE SCALEXIO rack or as an ISO 26262-certified tool.

## Follow-on priorities

1. Implement journal and INT-001/002/005/008/009.
2. Instrument CAN and fault transitions, implement INT-003/004/007.
3. Add GUI event viewer and project round-trip, implement INT-006/010.
4. Then extend DBC/ARXML, XCP-like calibration and UDS simulation.

### Event retention

The event journal holds meaningful events (CAN input transitions, timeout/recovery, and explicit variable writes). Routine plant ticks update only last-step status; they are not exported as journal events. Use a recording for continuous samples. Capacity and dropped-event counts apply only to journal evidence, so a long nominal run does not displace an early fault solely through plant ticks.
