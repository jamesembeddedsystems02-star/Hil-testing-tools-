# Lab 05 — Communication-matrix initial values

Independent dSPACE-inspired Bus Manager learning exercise.

## Goal
Recognize the difference between raw signal values and physical engineering units, initialize unmapped restbus signals from a DBC, and understand override and mapping precedence.

Save the following as a local training DBC:

```dbc
BU_: A B
BO_ 100 Temp: 2 A
 SG_ CoolantTemp : 0|8@1+ (1,-40) [-40|215] "degC" B
 SG_ Status : 8|4@1+ (1,0) [0|15] "" B
BA_ "GenMsgCycleTime" BO_ 100 100;
BA_ "GenSigStartValue" SG_ 100 CoolantTemp 130;
BA_ "GenSigStartValue" SG_ 100 Status 15;
```

Create a separate training project and import the DBC in Bus Manager. Remove or repair any mappings from the original ACC matrix that no longer resolve. Build and load the application, enable restbus, and start the platform. Inspect signal properties and the first Temp frame: expected payload 82 0F (hex), coolant temperature 90 degC and status 15. Force coolant temperature to 50 degC in Measurement ▸ Bus Navigator (select Temp, tick Override, forced value 50) and observe 5A 0F; clear the override and verify the original value returns.

Explicit integer raw start values override the attribute default; a mapped model value or a live override takes precedence over an unmapped start value. Configured counter handling retains its existing behavior. When neither start value nor other source exists, legacy physical-zero encoding is preserved. Signed start values are interpreted as signed raw integers; unsigned values are bounded by bit width, including 64-bit precision. Multiplex selectors initialize before active branches. Floating-point start attributes are not implemented; explicit attributes generate a warning. No multi-network or event-based transmission claim is made here.

Verification: DBC-START-001 tests the exact payload and override/reset; DBC-START-002 tests signed/default and multiplexed values; DBC-START-003 verifies raw range rejection and exact 64-bit encoding. This addresses the initial-value slice of issue #83; send-on-change, send-once and multiple matrices remain open.
