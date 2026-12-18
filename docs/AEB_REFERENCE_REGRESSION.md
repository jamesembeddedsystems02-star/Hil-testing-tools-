# AEB reference regression example

In Automation, select **Project → Templates → AEB regression example**. It creates a sequence and four uniquely named ModelDesk scenarios; existing scenarios are never overwritten. Save the project to persist them. Run offline, or build/load the configuration and run on the shared virtual platform. Open the result browser and export the HTML/PDF evidence using the existing report commands.

| Phase | Initial ego speed | Stationary target gap |
| --- | ---: | ---: |
| 1 | 20 km/h | 30 m |
| 2 | 40 km/h | 60 m |
| 3 | 50 km/h | 75 m |
| 4 | Default following scenario | Radar CAN loss 5.0–5.5 s |

For each stationary-target phase, record 15 seconds, check clearance above zero (positive 1 micrometer numeric lower bound), check collision flag, and evaluate first measured radar TTC < 1.5 s to AEB active within 0.22 s. These are educational reference thresholds, not regulatory or dSPACE specifications. If the controller stops using ACC without reaching the TTC trigger, the reaction requirement does not pass. The evaluation uses measured virtual samples and supplies plots and verdicts. There are no hardcoded reaction times or minimum distances. Model calibration can affect the outcome.

Phase 4 verifies healthy radar before suppression, invalid radar and degraded ACC mode during suppression, then recovered radar/mode after suppression ends. This is virtual bus behavior, **not UDS ReadDTCInformation or DTC verification**. No DTC or production ECU coverage is claimed. The original HTML mock-up includes other items (project management, breakpoints, test management, sensor simulation, report formats); this increment addresses the AEB regression workflow only.

Regression: AUT-AEB-REF-01 verifies scenario uniqueness, geometry, exact fault window, sequence JSON roundtrip, trace-based evaluation plots, and virtual radar timeout/recovery. It accepts genuine AEB requirement failure without masking it. Validate via normal Core and Windows UI CI before release.

Tracking: #142.
