# Lab 03 — Run an automated test on the shared virtual platform

Independent educational workbench, inspired by dSPACE AutomationDesk and ControlDesk workflows. No ASAM XIL conformance, hardware access, or real-time guarantees.

## Exercise
1. Open Configuration and build/load the default application. Stop any active Measurement recording.
2. In Measurement add ACC/Mode and ACC/RadarValidIn displays/plotters. Set a 20 ms recorder raster and choose those channels with no trigger.
3. Open Automation, select TC_BUS_RadarTimeout and leave the online recording checkbox selected. Click **Run on platform**. Its explicit Load scenario block downloads Radar CAN message loss; the normal platform timer is paused while the sequence owns the shared clock.
4. Switch to Measurement (or float the workspace), observe radar loss from 5 to 8 s and mode 3 during timeout; check the Bus Manager trace. At the end the platform is stopped and the Measurement recording is completed. Export the evidence and the separate **Online run report**.
5. Repeat and click Abort (or the platform Stop command). The result is Aborted with a phase-local timestamp; partial capture is retained. The ordinary Execute offline action remains independent.
6. Compare the online verdict and check times with the offline run. If intentional live manipulation or calibration was changed, expect different outcomes and document the difference.

## Semantics and limits
Online runs require a loaded application and an explicit first Load scenario block. They operate on the existing Bench, include current live bus overrides/switches, and reset on scenario download. A separate Automation capture samples at 20 ms; optional Measurement recording uses its configured channels/raster/trigger. Model stepping yields to the WPF UI, nominally one 20 ms delay per step, not a measured hard-real-time clock. The UI prevents a second clock owner and blocks rebuild/reset/project switch while a sequence is active. Online manual stimuli are allowed and can alter results; initial setup fingerprint, initial platform time, execution mode and verdict are recorded, but an exhaustive audit of live intervention is not claimed. Online reports are historical evidence, separate from current offline verdicts. Multi-target XIL APIs, breakpoints, parallel execution, precise wall-clock pacing and full provenance are still pending.

## Acceptance evidence
AUT-LIVE-001 verifies online/offline verdict and times on the actual built-in radar timeout scenario, with identical shared capture timestamps and values. AUT-LIVE-002 verifies abort and retained evidence. AUT-LIVE-003 rejects a sequence without explicit scenario download. Windows GUI smoke exercises shared recorder integration.
