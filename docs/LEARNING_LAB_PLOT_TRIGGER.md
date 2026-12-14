# Lab 04 — Independent Time Plotter triggering

Independent dSPACE-inspired ControlDesk exercise. A display trigger freezes a visual sweep; it is separate from starting or stopping a recording.

1. Build and load the default virtual application. In Measurement, add a Time Plotter for ACC/SetSpeed.
2. Select the plotter. In its Properties set leading raster 20 ms, enable display trigger, variable ACC/SetSpeed, condition >=, level 100, rising edge, pre-trigger 1 s, single-shot (Repeat unchecked). Apply properties.
3. Start the virtual bench at 80 km/h set speed. After two seconds, use Automation with a sequence or waveform to produce a 40 ms pulse at 120 km/h, then return to 80. The display detects the rising edge, retains pre-trigger data, draws an orange trigger marker and holds a ten-second sweep.
4. Run the same exercise with Measurement recorder active. Its channels, trigger, sampling rate and state are unchanged by the display trigger. Compare the captured timestamps and signal values.
5. Enable Repeat, apply and run two pulses more than one sweep apart. The first completed sweep remains visible while the display rearms; the second sweep replaces it when its trigger fires. Re-arm display explicitly clears the display history, not recording.
6. Repeat with a 100 or 500 ms leading raster. The condition is evaluated every 20 ms model sample, even between display raster boundaries. The trigger and sweep-end samples are retained; a coarse raster cannot reconstruct all intermediate values or guarantee capture of pulses shorter than a model step.

Trigger modes are false-to-true (rising), true-to-false (falling), and condition true (level). The threshold operator is evaluated before applying the edge mode. A reset clears display acquisition. Settings are persisted with the layout; acquisition data is transient. The leading raster is an educational storage cadence, not a separate real-time target task. Independent task execution remains tracked in #30.

Validation: PLOT-TRIG-001 checks the 40 ms pulse, 1 s pre-trigger, single-shot hold and unaffected recording. PLOT-TRIG-002 checks repeat and coarse off-raster trigger capture. PLOT-TRIG-003 checks falling/level modes and persisted settings. Windows TC-MEAS-07 exercises the actual property editor and plotter.
