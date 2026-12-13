namespace Hil.Core;

public static class MotionCoordinates
{
    // Scene Z is positive rearward. In the ego frame a fixed roadside point
    // moves rearward by the forward distance the ego has travelled.
    public static double RoadToEgoZ(double roadZ, double egoTravel) => roadZ + egoTravel;

    public static TrafficObject CreateActor(string name, string kind, double x, double roadZ,
        double lateralSpeed, double roadZVelocity, double start, double duration)
    {
        if (kind is not ("Car" or "Pedestrian"))
            throw new ArgumentException("Only cars and pedestrians can be model traffic.", nameof(kind));
        var traffic = new TrafficObject(name, kind, -roadZ - (kind == "Pedestrian" ? 2.36 : 4.4),
            x, -roadZVelocity, lateralSpeed, start, duration);
        traffic.Validate();
        return traffic;
    }
}
