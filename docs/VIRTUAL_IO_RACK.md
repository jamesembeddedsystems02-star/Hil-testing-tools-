# Virtual I/O Rack practice

Open **Virtual Rack · I/O**. This is an independent generic training simulator, inspired by a modular HIL bench. The slots, channel counts, ranges and logical isolation are examples, not specifications for dSPACE equipment. It does not access physical I/O or reproduce electrical faults, measurement accuracy or real-time timing.

| Slot | What is simulated |
| --- | --- |
| 01 Virtual CPU | Displays the shared model clock and platform run state |
| 02 Analog I/O | Four virtual 0–10 V output and input channels; every input can read one virtual output or be disconnected |
| 03 Digital I/O | Four virtual Boolean outputs and inputs, with independent loopback routing |
| 04 Virtual CAN | Displays the shared workbench bus enabled state and frame counter; configure messages and mappings in Bus Manager |
| 05 Input isolation | Logically disconnects the selected channel's analog and digital inputs, without changing the source outputs |

1. Select channel 1, enter **6.25** and select **Apply analog output**. Match the AO1 and AI1 readings.
2. Select channel 2, choose output **1** for its analog input and select **Apply loopback**. AI2 now follows AO1 even if AO2 is different.
3. Set channel 1 digital output high, then route DI2 to DO1. Compare analog and digital routes independently.
4. Select channel 2 and apply **Input isolation**. AI2 and DI2 read **unavailable**, not zero or low. Turning isolation off restores their loopbacks.
5. Select **Plant/EgoSpeed** in the read-only measurement list, set **0 V at 0 km/h** and **10 V at 100 km/h**, and map it to an analog output. Verify the scaled virtual voltage; values outside the configured range saturate. Applying a manual analog output returns that channel to manual mode. This mapping never changes ECU or model state.
6. **Reset rack** clears values, mappings and isolation, and restores matching output/input channels. The rack is an in-session exercise and is not persisted in the native project. Opening or creating a project resets it.

Core tests cover loopback, alternate routing, isolation, recovery, bad voltage, bad route, bad scaling and no model writes. The Windows workspace smoke suite exercises loopback and isolation through the rack view.
