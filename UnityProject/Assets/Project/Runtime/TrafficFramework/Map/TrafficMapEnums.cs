namespace Project.Traffic.Framework
{
    /// <summary>
    /// Map-agnostic junction traffic control kind.
    /// </summary>
    public enum TrafficControlKind : byte
    {
        None = 0,
        TrafficSignal = 1,
        Yield = 2,
        Stop = 3,
        Roundabout = 4
    }

    /// <summary>
    /// Map-agnostic turn maneuver category for junction connections.
    /// </summary>
    public enum TrafficTurnDirection : byte
    {
        Straight = 0,
        Left = 1,
        Right = 2,
        UTurn = 3,
        SlightLeft = 4,
        SlightRight = 5
    }

    /// <summary>
    /// Map-agnostic functional road classification used for priority and vehicle restrictions.
    /// </summary>
    public enum TrafficRoadClass : byte
    {
        Motorway = 0,
        Trunk = 1,
        Primary = 2,
        Secondary = 3,
        Tertiary = 4,
        Residential = 5,
        Service = 6,
        Unclassified = 7,
        LivingStreet = 8,
        Track = 9,
        Pedestrian = 10,
        Footway = 11,
        Cycleway = 12
    }
}
