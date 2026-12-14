# Global Scalar Motion workspace

Original WPF Viewport3D implementation, inspired by the simulation-driven workflow of dSPACE MotionDesk. No proprietary code, assets, file-format compatibility or affiliation.

## Operation
Open Motion in the integrated launcher. Run starts the shared longitudinal simulation; Stop pauses it and Reset restores the initial state. Select Chase, Driver or Overhead camera. Right-click the scene for camera or simulation commands. Toggle Radar overlay to show or hide the illustrative field of view; invalid radar also hides it. Change lead speed and radar validity from Scenario, and observe the same shared state in Measurement.

The ego vehicle stays at a camera-relative origin. Lane markings scroll according to integrated ego travel, and lead position is set from the simulated gap plus schematic vehicle length. The model steps at 20 ms of virtual time, with pose notifications at nominal 100 ms wall-clock timer intervals. No independent 30 FPS interpolation or deterministic real-time guarantee. The road is a limited straight highway, and distant objects may leave the view.

## Verification
MOT-001 checks trapezoidal travel integration; MOT-002 checks reset and repeatability; MOT-003 checks gap consistency. Generate the [complete regression CSV](TEST_CATALOG.md#complete-model-and-toolchain-results) for the tested checkout. The Windows GUI smoke test loads the crossing scenario in Motion and confirms the model object is rendered.

Manual GUI checks: launch the packaged EXE, select Motion, Run, verify lane movement and lead distance agree with Measurement; switch all three cameras; disable radar in Scenario and verify the cone disappears; Stop and verify motion freezes; Reset and verify original pose. Check right-click actions. Capture actual screenshots of each view.

## Model traffic
Scenario traffic (Scenario workspace ▸ Traffic) is part of the simulation: the radar tracks the nearest in-path object, AEB reacts and contact is detected as a collision. Motion renders these objects (gold cars, pedestrians) from the model state every update. *Crossing scenario* and *Cut-in scenario* in the Home ribbon download the corresponding model scenarios.

No 3D sensor physics, camera image synthesis, ego lateral dynamics, traffic intersections, recording/playback, physical ECU output or production-grade safety validation.

## Editable scene workspace
The scene explorer and object properties editor support insertion and removal of schematic cars, pedestrians, cones and traffic lights via toolbar or context menu. Select an object, edit name, lateral offset X, forward offset Z (negative is ahead), heading in degrees, Z signal and gain, and click Apply properties. The X offset is relative to the ego lane center. Z = base Z + gain × signal; choose Fixed, Following gap (m), or Ego travel (m). Default lead car uses base Z = -4.4 m, gain = -1, Following gap. Fixed ignores gain. The original ego vehicle and straight road remain fixed scene components. Save/Open scene persists editable objects in an original JSON format, not a dSPACE format; invalid values and unknown object types are rejected. Scene objects are visual only: insertion or editing does not add physical traffic actors or change the ADAS model, detection, or collision behavior. Traffic light is a static schematic.

### Additional Windows acceptance checklist (not yet executed)
- Add each object type and verify it appears in the scene explorer and viewport.
- Select a cone and apply X = -3.6, Z = -15, heading = 90, Fixed; verify its pose. Reject NaN and out-of-range inputs.
- Add a car with Following gap, gain -1, Z -4.4; run, pause and reset, verify mapped movement follows measured gap.
- Bind a cone to Ego travel with gain +1; verify movement toward the camera as ego travel increases.
- Save scene, delete an object, reopen scene, verify names, transforms and mappings restore. Try a malformed JSON file and confirm the existing scene is retained.
- Verify existing camera, radar overlay, simulation and regression behavior. Actual rendering requires Windows execution.

References: [MotionDesk live signal assignment](https://www.dspace.com/fr/fra/home/support/documentation.cfm?Language=en-us&Release=RLS2023-A&externalid=Topic_ov-00000004-0000-1347-1104-00000000008b_--_&helpsetid=MotionDeskTutorial), [AURELION successor announcement](https://www.dspace.com/en/pub/home/support/pli/elas/elassw/elamotiondesk.cfm).

## Timed trajectories
Each editable object now has lateral and relative Z velocities (m/s), motion start (virtual seconds from reset), and duration (seconds). Zero duration preserves the original fixed or signal-bound behavior. Position is evaluated from the current virtual time, not wall clock: elapsed = clamp(time - start, 0, duration). X = initial X + lateral velocity × elapsed; Z = initial Z + mapped signal × gain + relative Z velocity × elapsed. Motion holds at the endpoint, except for any continuing signal binding. Coordinates are ego-relative display axes. Existing JSON scenes without these fields default to zero motion. These timed trajectories apply to scene decorations only, which remain visualization-only. For traffic the ADAS model must react to, use the model scenarios described under *Model traffic*.

MOT-004 checks pre-start, midpoint and endpoint of a timed decoration; MOT-005 checks signal/velocity composition; MOT-006 checks reset and negative duration rejection. Manual acceptance: give a decoration a lateral velocity, run, pause, reset and verify start and end positions; save/reopen the scene and verify values persist. Verify the existing 3D camera and measurements remain functional. No physical ECU validation or rendered Windows acceptance is implied by automated tests.
