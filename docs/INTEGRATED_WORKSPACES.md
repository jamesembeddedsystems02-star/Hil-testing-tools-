# Integrated engineering workspaces

Independent educational virtual bench, not an official dSPACE tool.

One window hosts six tools that share one virtual platform; any tool can also be opened in its own window (quick access ⧉ or right-click its tab) and docks back when that window closes. Each tool has the same frame as the dSPACE tools it imitates: a ribbon (blue File tab, Home tab, tool tabs), a navigator pane on the left, the working area in the centre, a properties pane on the right and the Message Viewer at the bottom. The quick access toolbar (top left) and the status bar are global.

| Workspace | Panes | Ribbon tabs |
|---|---|---|
| Configuration | Project Manager · Signal chain + function block table · Properties Browser · Conflicts Viewer / Build Log | Home (check, build) · Signal Chain (function blocks, model ports) |
| Measurement | Project Manager + Variable Browser · Layout tabs · Instrument Selector + Properties · Calibration / Measurement configuration / Measurement Data Pool / Bus Navigator | Home (platform, recorder, data, Bus Navigator) · Layouting (instruments, layouts) · Calibration |
| Automation | Project Manager + Library Browser · Sequence Builder · Properties · Result Browser | Home (execute, report) · Project · Sequence |
| Scenario | Project Navigator · Scenario Editor (parameter set, maneuver, traffic, faults) · Scenario Preview | Home (download, online control) · Scenario |
| Motion | Scene Explorer · 3D view · Properties | Home (animation, observers, scenarios) · Playback (record, play, timeline) · Scene |
| Bus Manager | Buses Browser · Bus monitor / signal mapping · Properties (configuration; run-time manipulation is in Measurement ▸ Bus Navigator) | Home (restbus, monitor) · Communication Matrix · Mapping |

Verification: see TEST_CATALOG.md (automated) and USER_GUIDE.md section 7 (manual). Desktop timing is not hard real time. Physical I/O, floating/dockable panes inside a tool, parallel sequence branches and sensor rendering remain unimplemented; see DSPACE_GAP_REVIEW.md.

## Offline batch and experiment monitoring

Automation → Execute offline / Execute all use an isolated background worker with a modal edit lock. Progress shows sequence number and virtual time; Abort cancels the current sequence, remaining sequences do not execute. The live virtual bench is not the worker platform. Measurement → Bus Navigator → Live frame monitor uses the same bounded CAN trace as Bus Manager; select a message to filter or uncheck the filter to see all retained messages. Capture/replay/export remain in Bus Manager.
