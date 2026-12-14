# Lab 02 — Virtual I/O rack and fault insertion

Independent dSPACE-inspired learning exercise. No real voltage, PWM waveform, load current or physical fault insertion is generated.

## Objective

Configure a sensor/actuator signal chain, build the application, inject a modeled electrical fault, measure the ECU input and restore the nominal stimulus.

1. Create a default project. In Configuration inspect Driver controls/SetSpeed_Pot → Voltage In → AI 1 → SetSpeed_In (ACC/SetSpeed), and the AEB brake lamp → Digital Out → DO 1 route.
2. Build and load. In the **Virtual rack lab** tab set AI1 voltage to 2.5 V, enable Drive AI1, choose None and Apply virtual stimulus. Start the platform. Read rack: effective 2.5 V, set speed 108 km/h.
3. Open Measurement, filter IO/. Add plotters or displays for IO/AI1/Value and ACC/SetSpeed; record both. Each sample shares the same model-step timestamp.
4. In the rack lab choose OpenCircuit and Apply. On the next 20 ms step expect 0 V and 0 km/h. ShortToGround has the same numerical result; ShortToSupply gives 5 V and 216 km/h. These are bounded synthetic electrical values, not real fault voltages.
5. Clear the fault; the 2.5 V stimulus returns and the model input recovers to 108 km/h. Stop recording and inspect/export evidence. Reset clears stimulus override and faults.
6. Disconnect AI1's model port, rebuild and verify IO/AI1/Connected becomes 0 and it no longer drives the model. Restore the original route and rebuild.

## Supported channels

8 AI, 8 AO, 16 DI, 16 DO and 4 PWM duty channels. Analog 0–5 V is linearly mapped to the model variable's declared min/max, digital uses 0/1 with a midpoint threshold, PWM represents duty percent only. Outputs reflect their compiled model source after each step; simulated output fault affects the pin readback, not the model's command. No physical load feedback or custom voltage ranges yet.

Each channel exposes IO/<resource>/Connected, Value and Fault (integer 0 none, 1 open, 2 ground, 3 supply). Inputs additionally expose Stimulus and Override. Override off preserves existing direct model inputs; a temporary fault restores the captured pre-fault value on clearing when override is off. Explicit override is recommended for deterministic exercises. Reset restores defaults. Unconnected channels read zero. Fault/stimulus values are transient and not stored in project files.

## Verification

IO-LAB-001 tests scaling, open circuit, supply and recovery; IO-LAB-002 verifies digital output isolation, immutable compilation and unload; IO-LAB-003 checks synchronous capture and rejects recursive mappings. Configuration UI smoke exercises the nominal, open-circuit and recovery flow.

## Limitations / follow-up

This is the first executable non-CAN routing slice (#81, #32). Encoder, FPGA, custom conditioning, electrical load dynamics, pin-level physical I/O, independent scheduling and full EESPort API are not implemented. No actual short, open, power supply or vehicle actuator is controlled.
