# Lab 01 — Virtual CPU scheduling and deadline analysis

**Learning objective:** Understand period, offset, simulated execution cost, CPU utilization, start delay, response time, period deviation, and deadline miss. This lab is inspired by real-time task configuration and timing analysis workflows, not a dSPACE timing measurement or SCALEXIO target.

## Exercise

1. Launch the Windows workbench and open Configuration → Timing learning lab (bottom tab).
2. Select **Nominal example**. The 1 ms I/O, 10 ms ECU observer and 20 ms plant-exchange tasks are released for 1 virtual second. Expect 1000, 100 and 50 jobs, offered load 13.5%, zero missed deadlines.
3. Select **Overloaded example**. The I/O cost changes to 1200 microseconds per 1000 microseconds period. Expect offered load above 100% and missed deadlines.
4. Edit the costs or offsets and click **Analyze timing**. Use a slow task with period 20 ms, offset 0 and cost 2200 us alongside a fast task (1 ms, 0 ms, 100 us). Observe deadline misses caused by non-preemptive blocking even when offered load is below 100%.
5. Enter a task offset equal to its period and verify the input is rejected. Restore the nominal example.

The editor accepts name, period in milliseconds, offset in milliseconds, and simulated CPU cost in microseconds. The horizon is one second in the UI. The engine supports a 1–10000 ms horizon, 1–32 unique tasks, periods 1–60000 ms, and costs 1–1000000 us.

## Timing definitions

- Releases: scheduled arrivals in the half-open interval [0, horizon).
- Start delay: virtual dispatch time minus release.
- Response: completion minus release.
- Period deviation: absolute difference between consecutive starts and the nominal period.
- Deadline miss: completion after release plus period; completion exactly at the deadline passes.
- Offered load: sum of execution cost divided by period. Load below 100% is not a guarantee of schedulability in a non-preemptive system.

Jobs are dispatched shortest-period-first, non-preemptively; ties use declaration order then release order. Jobs released before the horizon are drained, including completions beyond it. There is no operating-system scheduling, interrupt execution, hardware jitter, or plant callback at these rates. The existing Bench/ACC plant still advances at 20 ms.

## Evidence

Regression cases TIMING-LAB-001, -002 and -003 verify deterministic releases, overload, blocking, offset boundaries and input rejection. The Configuration UI smoke test exercises nominal and overload controls. Capture the nominal and overloaded results in the lesson record. See [gap closure roadmap](HIL_LEARNING_LAB_ROADMAP.md) for remaining actual scheduler and I/O integration.

## Knowledge check

1. Can a task miss its deadline below 100% utilization? Yes: non-preemptive blocking, offsets and priorities can affect response.
2. Is a simulated 1 ms task proof of physical 1 ms execution? No.
3. Why separate response time and start delay? Execution cost contributes to response but not waiting delay.
4. What changes are required before physical HIL timing validation? A qualified real-time target, measured execution/latency, verified I/O and safety gates.
