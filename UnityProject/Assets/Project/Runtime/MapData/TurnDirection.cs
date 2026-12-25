using System;

namespace Project.Runtime.MapData
{
    /// <summary>
    /// Bitflags representing legal turning maneuvers permitted from a lane.
    /// Parsed from the OSM "turn:lanes" tag.
    /// </summary>
    [Flags]
    public enum TurnDirection : ushort
    {
        None = 0,
        Straight = 1 << 0,
        Through = Straight,
        Left = 1 << 1,
        Right = 1 << 2,
        SlightLeft = 1 << 3,
        SlightRight = 1 << 4,
        SharpLeft = 1 << 5,
        SharpRight = 1 << 6,
        UTurn = 1 << 7,
        All = Straight | Left | Right | SlightLeft | SlightRight | SharpLeft | SharpRight | UTurn
    }

    public static class TurnDirectionHelper
    {
        public static TurnDirection ParseTurnToken(string token)
        {
            if (string.IsNullOrEmpty(token)) return TurnDirection.None;

            TurnDirection result = TurnDirection.None;
            string[] subTokens = token.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);

            foreach (var sub in subTokens)
            {
                switch (sub.Trim().ToLowerInvariant())
                {
                    case "through":
                    case "straight":
                        result |= TurnDirection.Straight;
                        break;
                    case "left":
                        result |= TurnDirection.Left;
                        break;
                    case "right":
                        result |= TurnDirection.Right;
                        break;
                    case "slight_left":
                        result |= TurnDirection.SlightLeft;
                        break;
                    case "slight_right":
                        result |= TurnDirection.SlightRight;
                        break;
                    case "sharp_left":
                        result |= TurnDirection.SharpLeft;
                        break;
                    case "sharp_right":
                        result |= TurnDirection.SharpRight;
                        break;
                    case "u_turn":
                    case "reverse":
                        result |= TurnDirection.UTurn;
                        break;
                    case "none":
                        break;
                }
            }

            return result;
        }

        public static TurnDirection[] ParseTurnLanes(string turnLanesTag, int expectedCount)
        {
            TurnDirection[] turns = new TurnDirection[expectedCount];
            for (int i = 0; i < expectedCount; i++)
            {
                turns[i] = TurnDirection.All; // Default allow all if unspecified
            }

            if (string.IsNullOrEmpty(turnLanesTag)) return turns;

            string[] tokens = turnLanesTag.Split('|');
            for (int i = 0; i < Math.Min(tokens.Length, expectedCount); i++)
            {
                TurnDirection parsed = ParseTurnToken(tokens[i]);
                if (parsed != TurnDirection.None)
                {
                    turns[i] = parsed;
                }
            }

            return turns;
        }
    }
}
