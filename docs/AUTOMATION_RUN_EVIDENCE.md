# Automation: run identity, verdicts, and evidence

This is the virtual execution path in Global Scalar HIL. It follows the
test authoring → platform setup → stimulus → evaluation → report workflow
described in the [dSPACE AutomationDesk overview][dspace]. It does not
implement the dSPACE SDK, ASAM XIL, or physical test-bench control.

## Operator workflow

1. Open a native project and choose the starting scenario. Check the CAN
   database, restbus, signal mappings, and working-page calibration. Live Bus
   Navigator overrides and disabled messages (Measurement ▸ Bus Navigator) are
   ignored by default. Enable **Include live Bus Navigator manipulations** for
   intentional fault runs. The
   checkbox controls subsequent runs until you uncheck it and resets when
   you open a project.
2. In **Automation**, author the sequence, set expected conditions and
   tolerances, and apply the edits. Use **Load scenario** for any explicit
   reset during the sequence.
3. Choose **Execute** for one case or **Execute all** for the project. The
   runner starts from the selected scenario at time zero using a fresh
   offline platform. It does not inherit the live clock or vehicle state.
4. Inspect the verdict, the block evidence, and the phase number. **Passed**
   means an executed assertion passed and none failed; **Info** means no
   assertion produced a pass or fail. **Error** means execution or setup was
   invalid. None of these verdicts certifies a production ECU.
5. Use **Generate report** to export current evidence. The report counts
   included and omitted sequences. If no current result exists, it refuses
   to write a report. Open an older exported report as historical evidence
   only; it is not refreshed when the project changes.

## Reuse a sequence through project aliases

1. In **Automation → Properties → Project variable aliases**, enter one
   binding per line, for example `VehicleSpeed=Plant/EgoSpeed`, then choose
   **Apply project aliases**.
2. In a variable-using block, select or type `$VehicleSpeed`. Direct variable
   paths still work and need no aliases. Read, check, wait, branch, write and
   ramp blocks use the same resolution rules; write and ramp still require
   a writable target and a value within its range.
3. To reuse the sequence, change the binding to a compatible path and apply
   it. Keep units and meaning consistent: alias remapping does not convert
   units. Changing a mapping invalidates earlier current verdicts. Save the
   native project to keep the map. Sequence JSON keeps the reference, so a
   receiving project must define the bindings before running it.

Aliases are case-sensitive, cannot chain, and must map to an available
variable. The HTML run evidence records the map, and the setup fingerprint
includes it. This is a native virtual training workflow, not ASAM XIL file
exchange, failure-insertion support, or a physical ECU result.

## What is retained

- Every run gets a UUID, a UTC start time, and separate SHA-256 fingerprints for
  the applied sequence and the starting setup. The setup covers the full
  scenario library conservatively, starting scenario, calibration, model
  raster, DBC text, signal mappings, and restbus switch. It includes the
  manipulation policy, and hashes override/disabled-message values only when
  that policy includes them and restbus is enabled. The run log and report
  preserve which live manipulations were present at start, and whether they
  were included or ignored. The hash is not a digital signature.
- Applied edits or a different setup make a previous result unavailable as the
  current verdict. An unrun sequence never displays another sequence's results.
- A scenario load ends the old phase before starting the next. Block times
  are phase-local, and reports name each phase and state its offset from the
  start of the run. Phase charts are downsampled to 100 ms and do not replace
  the 20 ms model evaluations or a bench trace.
- This version retains one run per sequence in memory. Export results before
  reopening a project. Sequence JSON remains native; it is not an AutomationDesk
  project exchange format. The HTML contains run and evidence summaries, not an
  exact replay bundle, persistent archive, or signed audit log.
- No sequence can exceed 3,600 total virtual seconds, 256 phases, 100,000
  executed blocks, or 1,000 iterations in a single loop. Time-based blocks
  must align with the 20 ms model step. A timeout's full window must fit the
  remaining run budget.

## Gate before any physical bench is enabled

Provide the actual bench target and authorized interface, verified I/O and
units, safe output defaults and a safe-stop procedure, and supported hardware/
driver versions. Run an end-to-end acceptance test with synchronized bench
evidence, including restart, loss of connection, timing, and response to
an aborted test. The offline implementation enables none of those outputs.
The Virtual Rack remains separate.

[dspace]: https://www.dspace.com/en/ltd/home/products/sw/test_automation_software/automationdesk.cfm
