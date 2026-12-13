# Software-only toolchain parity and acceptance criteria

Independent virtual ADAS test bench; dSPACE public documentation is a functional reference, not a compatibility or certification claim. No physical hardware, drivers, electrical fault insertion, real field testing or hard real-time guarantees are in scope.

## Review cycle
For every workspace change, record reference product/version and documentation URL, candidate commit, build number, option ID, expected behavior, actual behavior, test ID, evidence and remaining gap. Inventory menus, toolbar, context menus, dialogs, tabs, properties, shortcuts and command states. Exercise normal/boundary/invalid inputs, cancellation, reset, save/reopen, running/stopped state and cross-workspace effects. Track Missing, Partial, Implemented-unverified, Passed, Failed or Out-of-scope. Unknown reference options must be marked unknown.

## Initial development backlog (not runtime certification)

| Workspace | Acceptance scope | Starting assessment | Current implementation |
|---|---|---|---|
| Configuration | Editable virtual I/O pins, model blocks, signal connections, validation, save/load | Basic fixed chain | Editable signal chain, resources, conflicts, build; saved in project |
| Measurement | Writable permitted parameters, instrument configuration, recording, playback, export | Basic live plots | Variable Browser, 6 instruments on a free layout, calibration pages, recorder, MF4/CSV; recording review with cursor |
| Automation | Editable sequences, assertions, delays, fault steps, results, repeatability | Basic regression runner | Block sequences, assertions, waits, writes (incl. fault inputs), results, HTML report |
| Scenario | Road, vehicle, traffic, maneuvers, validation, persistence | Basic parameters | Parameter sets, maneuvers, traffic, faults, validation, JSON; no road editor |
| Motion | Scene editor, synchronized trajectories, views, selection, playback, object-to-sensor consistency | Partial visual model | Model traffic rendered and sensed consistently; in-memory animation recording and offline playback |
| Bus Manager | DBC/ARXML import, message/signal browser, virtual CAN/CAN FD, mapping and restbus | Read-only signal catalog | DBC import, browser, restbus, mapping, timeout, manipulation, monitor, ASC; virtual CAN FD payloads and ASC records; no ARXML import |
| Virtual fault injection | Software pin faults, sensor validity, timeouts, diagnostic response, recovery | Partial radar validity toggle | Sensor validity, CAN message loss/timeout, signal overrides; no UDS/DTC |
| Virtual ECU | Closed-loop ECU interface, simulated UDS/DTC behavior, electrical I/O model | Missing independent ECU interface | ACC receives radar status over virtual CAN; no UDS/DTC |
| Sensor simulation | Model-based detection, occlusion, range and virtual sensor data | Basic illustrative overlay | Nearest in-path target within range; no occlusion |

## Implementation evidence

This table links the implementation and relevant checks for the statuses most likely to change. Consult the [regression catalog](TEST_CATALOG.md) and the commit's CI artifacts for actual run results; a code reference is not proof that Windows UI acceptance passed.

| Capability | Implemented scope | Evidence |
|---|---|---|
| Measurement stop trigger | Single signal condition stops an active recording; start condition, pre-trigger buffer and duration-based stop are also available. Multi-stage trigger chains are not implemented. | [Recorder tests REC-010 through REC-012](../src/Hil.Core/VirtualTestSuite.Toolchain.cs), [Measurement controls](../src/Hil.Desktop/MeasurementView.cs) |
| Measurement recording review | Opens a recording for inspection with a time cursor; not live-bench replay. | [Measurement view and UI self-check](../src/Hil.Desktop/MeasurementView.cs) |
| Motion playback | Records the online model animation into memory and plays it back offline; no animation export. | [Motion view and UI self-check](../src/Hil.Desktop/MotionView.cs) |
| CAN FD | Valid CAN FD payload lengths in the virtual bus/DBC model and CAN FD ASC export. No physical bus timing or hardware claim; ARXML import and trace replay are separate gaps. | [DBC-105](../src/Hil.Core/VirtualTestSuite.DbcCodec.cs), [FIX-010](../src/Hil.Core/VirtualTestSuite.BusIssues.cs) |

## Release gates
Run unit, integration and regression tests; build and package Windows application; perform actual Windows GUI acceptance or explicitly mark it unverified. Keep screenshots and logs associated with the tested commit. Verify end-to-end scenarios spanning configuration, scenario, communication, measurement, fault injection and automation. Never equate successful compilation or model-only tests with full UI validation. Use development branches and PRs for implementation; do not merge unverified changes. Report limitations, discrepancies, failures and next priorities. No production or physical ECU validation claims.
