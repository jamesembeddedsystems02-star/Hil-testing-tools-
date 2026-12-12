# Global Scalar Motion workspace

Original WPF Viewport3D implementation, inspired by the simulation-driven workflow of dSPACE MotionDesk. No proprietary code, assets, file-format compatibility or affiliation.

## Operation
Open Motion in the integrated launcher. Run starts the shared longitudinal simulation; Stop pauses it and Reset restores the initial state. Select Chase, Driver or Overhead camera. Right-click the scene for camera or simulation commands. Toggle Radar overlay to show or hide the illustrative field of view; invalid radar also hides it. Change lead speed and radar validity from Scenario, and observe the same shared state in Measurement.

The ego vehicle stays at a camera-relative origin. Lane markings scroll according to integrated ego travel, and lead position is set from the simulated gap plus schematic vehicle length. The model steps at 20 ms of virtual time, with pose notifications at nominal 100 ms wall-clock timer intervals. No independent 30 FPS interpolation or deterministic real-time guarantee. The road is a limited straight highway, and distant objects may leave the view.

## Verification
MOT-001 checks trapezoidal travel integration; MOT-002 checks reset and repeatability; MOT-003 checks gap consistency. The regression suite now has ten tests. Windows build and GUI acceptance are separate gates.

Manual GUI checks: launch the packaged EXE, select Motion, Run, verify lane movement and lead distance agree with Measurement; switch all three cameras; disable radar in Scenario and verify the cone disappears; Stop and verify motion freezes; Reset and verify original pose. Check right-click actions. Capture actual screenshots of each view.

No 3D sensor physics, camera image synthesis, lateral dynamics, traffic intersections, recording/playback, physical ECU output or production-grade safety validation.
