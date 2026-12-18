namespace Hil.Core;

/// <summary>Educational net longitudinal acceleration actuator. Not a tyre, brake hydraulic or vehicle-specific model.</summary>
public sealed record VehicleDynamicsSettings(double InitialRoadFriction = 0.9, double ActuatorTimeConstant = 0.15)
{
    public const double Gravity = 9.81;
    public void Validate()
    {
        if (!double.IsFinite(InitialRoadFriction) || InitialRoadFriction < 0.05 || InitialRoadFriction > 1)
            throw new ArgumentOutOfRangeException(nameof(InitialRoadFriction), "Road grip must be 0.05–1.");
        if (!double.IsFinite(ActuatorTimeConstant) || ActuatorTimeConstant < 0.02 || ActuatorTimeConstant > 2)
            throw new ArgumentOutOfRangeException(nameof(ActuatorTimeConstant), "Actuator time constant must be 0.02–2 seconds.");
    }
}
