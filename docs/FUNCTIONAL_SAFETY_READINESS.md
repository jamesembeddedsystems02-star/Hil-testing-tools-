# Functional-safety readiness — virtual engineering tool

**Status: NOT QUALIFIED / NOT APPROVED for production safety verification.** This is an engineering evidence mechanism for a software-only platform, not an ISO 26262 safety case, certified tool, real ECU, or real-time HIL bench. It does not assign an ASIL or tool confidence level. The simplified models do not establish vehicle behavior.

## Scope and traceability
| Requirement IDs | Intended virtual requirement | Evidence |
|---|---|---|
| V-AEB-20/40/50-SETUP | Correct initial nominal speed and gap | Per-block actual values |
| V-AEB-20/40/50-GAP | Positive minimum gap and no collision | Full-rate gap band and collision checks |
| V-AEB-20/40/50-REACTION | TTC event occurs and AEB active within 0.22 s | Measured trigger and event delay; absent event fails |
| V-AEB-20/40/50-CONTROLLED | Independent trigger-positive fixture: equal initial speeds, synthetic target speed step at 0.10 s; TTC < 1.5 s, AEB within 0.22 s; no contact | Full-raster measured stimulus, trigger and event evidence |
| V-RADAR-LOSS-RECOVERY | Radar validity and ACC mode respond to 500 ms CAN loss | Five pre/during/post checks |
| V-RADAR-DTC | Local simulator DTC qualification, recovery history and reset | Actual local inspector response |
| ECU-ISOLATION-* | Each of 24 synthetic domains independently faults and recovers | Availability, fault state, signal bounds, reset |

The original 30/60/75 m stationary-target cases remain unchanged. Their absent TTC trigger remains a failed reaction check; passing the controlled stimulus does not overwrite or waive it. The controlled lead-speed discontinuity is a software test fixture, not a physically valid target maneuver. Default calibration and limits remain unchanged. Negative controls remove the stimulus or disable the modeled AEB threshold only in a dedicated test, and must not pass acceptance.

These illustrative thresholds are inherited from the educational AEB reference, not OEM-approved safety requirements. No test is allowed to turn missing evidence or a failed acceptance into a PASS. Any failed/error acceptance blocks the strict virtual acceptance command. An engineering release can still be packaged with explicit NOT QUALIFIED labeling and the acceptance evidence, to permit diagnosis; it is not a production release.

## Tool hazards and controls
| Hazard | Current control | Outstanding qualification evidence |
|---|---|---|
| False PASS / missing test | Separate acceptance verdict; nonempty unique inventory; prior case ID guard | Independent requirement review and fault injection of the test evaluator |
| Stale result or uncontrolled stimulus | Evidence fingerprints, batch invalidation, residual virtual electrical warnings | Independent robustness assessment and real bench interlocks |
| Incorrect timing/model | 20 ms fixed virtual raster, timing and repeatability regression | Real-time scheduler measurement, validated plant models, HIL timing budget |
| Corrupt results or deployment | CI logs/artifacts; checksum release | Signed qualified binary, independent package execution, access control and audit retention |
| Incomplete diagnostics | Local fixture with explicit responses | Real ECU DTC specification, UDS transport and physical fault injection |

## Run
```
dotnet run --project tests/Hil.SmokeTests/Hil.SmokeTests.csproj -c Release -- --safety-evidence safety-evidence.json
dotnet run --project tests/Hil.SmokeTests/Hil.SmokeTests.csproj -c Release -- --require-safety-acceptance safety-evidence.json
```
The first command reports acceptance even when it is blocked (software regression pipeline needs evidence). The second fails on any non-PASS check. CI stores both platform reports, and the manual strict acceptance workflow must not be interpreted as production approval even if all virtual cases pass. The report records the GitHub source revision in CI; a local run is marked unpinned.

## Required before production use
Define intended tool use and safety-related requirements with owners, acceptance limits, traceability, configuration and change management. Perform tool impact and error-detection assessment, determine tool confidence/qualification activities, independent verification, controlled real ECU/bench validation, calibrated hardware, emergency stop and interlocks, regression and confirmation reviews. Document unresolved deviations and obtain authorized safety release approval. No automated count or virtual PASS substitutes for these.

Reference: ISO 26262-4:2018 (system development, integration and validation), https://www.iso.org/standard/68386.html; ISO 26262-8:2018 (supporting processes including confidence in software tools), https://www.iso.org/standard/68390.html. These public summaries are context, not a clause-level compliance assessment.
