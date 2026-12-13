# Build 40: virtual workbench maintenance

This is a Windows x64 maintenance release of the software-only Global Scalar HIL
workbench. It is not dSPACE software, an ASAM XIL implementation, or evidence
of validation on a physical ECU or real-time bench.

| Area | Change |
| --- | --- |
| Automation | Keeps verdicts tied to the applied sequence and configuration, records run identity and each scenario phase, and excludes outdated verdicts from reporting. Temporary Bus Manager manipulation is excluded by default and can be included explicitly with its settings listed in the report. |
| Native projects | Recovers projects containing an ambiguous legacy DBC mapping, preserves the unresolved data, and blocks execution until the user explicitly resolves the mapping. Main already included a Save / Don't save / Cancel prompt when closing a modified project. |
| Recorder | Start and stop triggers support explicit edge detection and retain the named level-sensitive option. |
| Virtual CAN | Honors DBC default cycle times and start delays, reports unsupported send modes, journals receiver changes and timeout transitions, and preserves the training counter when sample DBC line endings change. |
| Windows workbench | Ignores null entries in saved pane preferences, clamps invalid sizes, and stops the virtual clock and finalizes capture if a live view callback fails. |
| Documentation | Links parity claims to commit-specific test evidence and records the boundaries of supported formats. |

See [Automation run evidence](AUTOMATION_RUN_EVIDENCE.md) and
[software parity acceptance](SOFTWARE_PARITY_ACCEPTANCE.md). The separate
feature backlog, including native/exchange format expansion, physical-bench
integration, and the deferred virtual rack work, is not part of this release.
