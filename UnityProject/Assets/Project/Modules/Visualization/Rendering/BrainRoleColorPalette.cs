using Unity.Mathematics;
using UnityEngine;

namespace Project.Visualization.Rendering
{
    /// <summary>Shared material buckets for live brain roles and pre-colored instance buffers.</summary>
    public static class BrainRoleColorPalette
    {
        private static readonly Color[] InstancePaletteColors =
        {
            new Color(0.12f, 0.82f, 1.00f, 1f), // 0: Cyan (Aggressive)
            new Color(0.20f, 0.88f, 0.36f, 1f), // 1: Emerald Green (Normal)
            new Color(1.00f, 0.36f, 0.12f, 1f), // 2: Amber/Orange-Red (Cautious)
            new Color(1.00f, 0.88f, 0.20f, 1f), // 3: Bright Gold (Overtake)
            new Color(0.84f, 0.88f, 0.94f, 1f)  // 4: Neutral Fallback
        };

        public static Color ResolveColor(string brainId) => InstancePaletteColors[ResolveBucket(brainId)];

        internal static Color GetBucketColor(int bucket) => InstancePaletteColors[bucket];

        internal static int ResolveBucket(string brainId)
        {
            switch (brainId)
            {
                case "aggressive": return 0;
                case "normal": return 1;
                case "cautious": return 2;
                case "overtake": return 3;
                default: return 4;
            }
        }

        internal static int ResolveInstanceColorBucket(in float4 color)
        {
            int bestBucket = 4;
            float bestDistSq = float.MaxValue;
            for (int b = 0; b < InstancePaletteColors.Length; b++)
            {
                Color p = InstancePaletteColors[b];
                float dr = color.x - p.r;
                float dg = color.y - p.g;
                float db = color.z - p.b;
                float distSq = dr * dr + dg * dg + db * db;
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    bestBucket = b;
                }
            }
            return bestBucket;
        }
    }
}
