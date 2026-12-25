namespace Project.Runtime.MapData
{
    /// <summary>
    /// OSM turn restriction relation types (Relation:restriction).
    /// </summary>
    public enum RestrictionType : byte
    {
        NoLeftTurn = 0,
        NoRightTurn = 1,
        NoStraightOn = 2,
        NoUTurn = 3,
        OnlyLeftTurn = 4,
        OnlyRightTurn = 5,
        OnlyStraightOn = 6
    }

    public static class RestrictionHelper
    {
        public static bool TryParse(string restrictionValue, out RestrictionType type, out bool isBanned)
        {
            type = RestrictionType.NoLeftTurn;
            isBanned = true;

            if (string.IsNullOrEmpty(restrictionValue)) return false;

            switch (restrictionValue.Trim().ToLowerInvariant())
            {
                case "no_left_turn":
                    type = RestrictionType.NoLeftTurn;
                    isBanned = true;
                    return true;
                case "no_right_turn":
                    type = RestrictionType.NoRightTurn;
                    isBanned = true;
                    return true;
                case "no_straight_on":
                    type = RestrictionType.NoStraightOn;
                    isBanned = true;
                    return true;
                case "no_u_turn":
                    type = RestrictionType.NoUTurn;
                    isBanned = true;
                    return true;
                case "only_left_turn":
                    type = RestrictionType.OnlyLeftTurn;
                    isBanned = false;
                    return true;
                case "only_right_turn":
                    type = RestrictionType.OnlyRightTurn;
                    isBanned = false;
                    return true;
                case "only_straight_on":
                    type = RestrictionType.OnlyStraightOn;
                    isBanned = false;
                    return true;
                default:
                    return false;
            }
        }
    }
}
