namespace Project.Runtime.MapData
{
    /// <summary>
    /// Directionality classification for roads.
    /// </summary>
    public enum OnewayType : sbyte
    {
        /// <summary>
        /// Travel permitted only opposite to the OSM way node ordering (oneway=-1).
        /// Centerlines are inverted for simulation travel.
        /// </summary>
        Backward = -1,

        /// <summary>
        /// Bi-directional road with forward and backward travel (oneway=no / absent).
        /// </summary>
        TwoWay = 0,

        /// <summary>
        /// Travel permitted only in the direction of OSM way nodes (oneway=yes / 1 / true).
        /// </summary>
        Forward = 1,

        /// <summary>
        /// Tidal / reversible lane flow. Fallback treated as TwoWay for simulation.
        /// </summary>
        Reversible = 2
    }

    public static class OnewayHelper
    {
        public static OnewayType ParseOnewayTag(string onewayValue, string junctionValue, RoadClass roadClass)
        {
            // Roundabouts are implicitly oneway forward
            if (!string.IsNullOrEmpty(junctionValue) && junctionValue.Trim().ToLowerInvariant() == "roundabout")
            {
                return OnewayType.Forward;
            }

            if (!string.IsNullOrEmpty(onewayValue))
            {
                switch (onewayValue.Trim().ToLowerInvariant())
                {
                    case "yes":
                    case "1":
                    case "true":
                        return OnewayType.Forward;
                    case "-1":
                    case "reverse":
                        return OnewayType.Backward;
                    case "no":
                    case "0":
                    case "false":
                        return OnewayType.TwoWay;
                    case "reversible":
                    case "alternating":
                        return OnewayType.Reversible;
                }
            }

            // Motorways are implicitly oneway forward unless explicitly tagged otherwise
            if (roadClass == RoadClass.Motorway || roadClass == RoadClass.MotorwayLink)
            {
                return OnewayType.Forward;
            }

            return OnewayType.TwoWay;
        }
    }
}
