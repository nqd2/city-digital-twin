namespace Project.Runtime.MapData
{
    /// <summary>
    /// Traffic control device or right-of-way rule applied to a junction.
    /// </summary>
    public enum TrafficControlType : byte
    {
        /// <summary>
        /// Uncontrolled / standard right-hand priority intersection.
        /// </summary>
        Uncontrolled = 0,

        /// <summary>
        /// Yield / Give Way sign (highway=give_way).
        /// </summary>
        Yield = 1,

        /// <summary>
        /// Stop sign (highway=stop).
        /// </summary>
        Stop = 2,

        /// <summary>
        /// Fixed or actuated traffic signal lights (highway=traffic_signals).
        /// </summary>
        TrafficSignal = 3,

        /// <summary>
        /// Roundabout circulation yield rule (incoming traffic yields to circulating traffic).
        /// </summary>
        RoundaboutYield = 4
    }
}
