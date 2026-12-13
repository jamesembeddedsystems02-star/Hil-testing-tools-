# Motion workspace: place, run and validate traffic

1. In **Motion → Home**, pick a scenario from the project or built-in library.
   **Load scenario** resets the model; **Load & run** also starts time. Loading
   a new built-in into an older project adds it without replacing existing
   scenarios. Save the project to keep it.
2. Select **Road overhead** to view the same patch of road as the ego moves.
   Its fixed roadside posts are visual reference points. **Ego overhead**,
   **Chase** and **Driver** follow the ego and intentionally show stationary
   objects moving backward relative to the vehicle.
3. In **Scene**, placed objects are visualization only. New objects default
   to **Road-fixed** so zero-velocity props do not follow the ego. Older scene
   JSON 'Fixed' objects retain their legacy ego-relative behavior; change
   their reference if the world anchor is intended.
4. To simulate a car or pedestrian, place a road-fixed prop, edit its
   X/Z coordinates and velocities, **Apply properties**, then **Use selected
   as actor**. This creates a named project scenario variant and replaces the
   prop with a model actor. Negative Z velocity means forward; the modeled
   forward speed starts at time zero, while start and duration apply to
   lateral motion. Set the prop heading to zero before converting. Cones and
   traffic lights remain props. Edit saved model actors in **Scenario → Traffic**.
5. Confirm a model actor changes the target and controller state only when
   appropriate. A prop cannot trigger radar, simulated braking, or collision.

| New example | What to check |
| --- | --- |
| Adjacent lane overtaking | The adjacent vehicle passes; radar keeps the in-lane target. |
| Right-lane merge | A slower car becomes the target when it enters the ego path. |
| Lead cut-out to stopped vehicle | The moving target leaves the lane; the stopped car becomes the target and virtual AEB brakes. |
| Staged pedestrian crossings | The two pedestrians follow different timed cross-lane trajectories; the active target changes. |
| Queue stop and go | The ego slows behind the lead and resumes following when the queue moves. |

The simulator uses scripted constant longitudinal speeds, timed lateral
motion and a simplified target/controller model. There is no tire or
steering dynamics, pedestrian gait, road physics, validated sensor realism,
or physical ECU evidence. Treat all verdicts as virtual training results.
