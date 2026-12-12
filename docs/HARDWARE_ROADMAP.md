# Physical HIL roadmap and safety gates

Current software is virtual-only. This document is a planning reference, not a wiring instruction or authorization to energize an ECU.

| Stage | Deliverable | Exit evidence |
|---|---|---|
| 0 | Virtual bench and versioned project schema | Repeatable tests and documented model limitations |
| 1 | Abstract target API and virtual bus | Signal read/write, timeouts, disconnect and safe error handling tested |
| 2 | Isolated CAN adapter with virtual loopback first | Known DBC, bitrate, bus load, timestamp and error recovery verified |
| 3 | Separate real-time target | Measured worst-case loop timing, jitter, deadline handling, watchdog |
| 4 | Protected bench electrical interface | Reviewed pinout, voltage/current limits, isolation, termination and power sequencing |
| 5 | Independent safety controls | Physical emergency stop, current limits, fail-safe outputs and interlocks tested without ECU |
| 6 | ECU integration | Approved ECU-specific bench procedure, supervised commissioning and regression evidence |

## Proposed topology
```mermaid
flowchart LR
  PC[Windows engineering PC] --> API[Proposed target API]
  API --> RT[Separate real-time target]
  RT --> IO[Validated protected I/O and bus interfaces]
  IO <--> ECU[ECU under test]
  PSU[Current-limited bench supply] --> ECU
  ESTOP[Independent emergency stop and interlocks] --> PSU
  ESTOP --> IO
```

Candidate technologies: C++ on Linux PREEMPT_RT, SocketCAN/CAN FD, Python automation, FMI and an XIL-inspired target API. They are future options, not implemented dependencies. Actual dSPACE compatibility is not claimed.

## Bench acceptance checklist
- Confirm ECU part number, reviewed connector pinout and electrical specifications.
- Validate supply limits, grounding/isolation, termination and wiring with appropriate instruments.
- Verify safe de-energized state, independent emergency stop, watchdog and communication-loss response before attaching the ECU.
- Use a non-vehicle bench with actuator energy isolated; never test these experimental controls on public roads.
- Review fault insertion procedures and limits with qualified engineers. No direct shorting or arbitrary voltage injection.
- Record equipment identity, software versions, test requirements, measured timings and evidence.
- Obtain engineering sign-off before any production or safety-related use.

No physical drivers, real-time guarantees, certification or OEM validation exist in the current repository.
