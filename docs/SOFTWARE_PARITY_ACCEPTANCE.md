# Software-only toolchain parity and acceptance criteria

Independent virtual ADAS test bench; dSPACE public documentation is a functional reference, not a compatibility or certification claim. No physical hardware, drivers, electrical fault insertion, real field testing or hard real-time guarantees are in scope.

## Review cycle
For every workspace change, record reference product/version and documentation URL, candidate commit, build number, option ID, expected behavior, actual behavior, test ID, evidence and remaining gap. Inventory menus, toolbar, context menus, dialogs, tabs, properties, shortcuts and command states. Exercise normal/boundary/invalid inputs, cancellation, reset, save/reopen, running/stopped state and cross-workspace effects. Track Missing, Partial, Implemented-unverified, Passed, Failed or Out-of-scope. Unknown reference options must be marked unknown.

## Initial development backlog (not runtime certification)

| Workspace | Acceptance scope | Starting assessment |
|---|---|---|
| Configuration | Editable virtual I/O pins, model blocks, signal connections, validation, save/load | Basic fixed chain |
| Measurement | Writable permitted parameters, instrument configuration, recording, playback, export | Basic live plots |
| Automation | Editable sequences, assertions, delays, fault steps, results, repeatability | Basic regression runner |
| Scenario | Road, vehicle, traffic, maneuvers, validation, persistence | Basic parameters |
| Motion | Scene editor, synchronized trajectories, views, selection, playback, object-to-sensor consistency | Partial visual model |
| Bus Manager | DBC/ARXML import, message/signal browser, virtual CAN/CAN FD, mapping and restbus | Read-only signal catalog |
| Virtual fault injection | Software pin faults, sensor validity, timeouts, diagnostic response, recovery | Partial radar validity toggle |
| Virtual ECU | Closed-loop ECU interface, simulated UDS/DTC behavior, electrical I/O model | Missing independent ECU interface |
| Sensor simulation | Model-based detection, occlusion, range and virtual sensor data | Basic illustrative overlay |

## Release gates
Run unit, integration and regression tests; build and package Windows application; perform actual Windows GUI acceptance or explicitly mark it unverified. Keep screenshots and logs associated with the tested commit. Verify end-to-end scenarios spanning configuration, scenario, communication, measurement, fault injection and automation. Never equate successful compilation or model-only tests with full UI validation. Use development branches and PRs for implementation; do not merge unverified changes. Report limitations, discrepancies, failures and next priorities. No production or physical ECU validation claims.
