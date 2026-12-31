using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Project.Geometry.Core.Buildings
{
    /// <summary>
    /// Pure C# deterministic picker choosing library tube houses for a row of lots along one street.
    /// Operates on <see cref="BuildingVariantSpec"/> so Project.Geometry.Core stays decoupled from
    /// Unity MonoBehaviours and city-specific Configuration assemblies.
    /// </summary>
    internal static class TubeHousePicker
    {
        public struct Lot
        {
            public float depth;                  // metres from the facade line to the back of the house
            public bool openLeft, openRight;     // nothing built right beside that side wall (gap, corner)
        }

        public struct Choice
        {
            public BuildingVariantSpec variant;
            public bool hasVariant;
            public float depthScale;             // localScale.z
            public bool exposedLeft, exposedRight;
        }

        public const float ExposeStep = 6.0f;
        public const float SmoothSkyline = 0.75f;

        /// <summary>Best baked depth bucket for a lot and the scale that makes it fit.</summary>
        public static (float bucket, float scale) FitDepth(IEnumerable<float> buckets, float lotDepth, Vector2 range)
        {
            float best = 0f, bestScale = 1f, bestErr = float.MaxValue;
            foreach (var b in buckets.Distinct())
            {
                if (b <= 0.01f) continue;
                float s = lotDepth / b;
                float clamped = Mathf.Clamp(s, range.x, range.y);
                float err = Mathf.Abs(clamped * b - lotDepth) * 10f + Mathf.Abs(Mathf.Log(Mathf.Max(clamped, 0.01f)));
                if (err < bestErr) { bestErr = err; best = b; bestScale = clamped; }
            }
            return (best, bestScale);
        }

        private static string Tag(bool l, bool r) => l && r ? "LR" : l ? "L" : r ? "R" : "";

        public static Choice[] PickRow(
            IReadOnlyList<BuildingVariantSpec> library,
            IReadOnlyList<Lot> lots,
            bool cornerLeft,
            bool cornerRight,
            int seed)
        {
            int n = lots?.Count ?? 0;
            if (n == 0 || library == null || library.Count == 0)
                return new Choice[n];

            var tubes = library.Where(v => v.IsValid && v.Type == "tube").ToArray();
            if (tubes.Length == 0)
                return new Choice[n];

            var buckets = tubes.Select(v => v.Depth).ToArray();
            var range = tubes[0].DepthScale;
            var rng = new System.Random(seed);
            var res = new Choice[n];
            var fit = new (float bucket, float scale)[n];

            // Pass 1: party-wall houses everywhere, avoiding the same variant twice in a row
            for (int i = 0; i < n; i++)
            {
                fit[i] = FitDepth(buckets, lots[i].depth, range);
                var pool = tubes.Where(v => string.IsNullOrEmpty(v.Exposed) && Mathf.Approximately(v.Depth, fit[i].bucket)).ToArray();
                if (pool.Length == 0) pool = tubes;

                bool hasPrev = i > 0 && res[i - 1].hasVariant;
                BuildingVariantSpec prev = hasPrev ? res[i - 1].variant : default;
                var cand = hasPrev ? pool.Where(p => p.VariantId != prev.VariantId).ToArray() : pool;
                if (hasPrev && rng.NextDouble() < SmoothSkyline)
                {
                    var near = cand.Where(p => Mathf.Abs(p.Floors - prev.Floors) <= 1).ToArray();
                    if (near.Length > 0) cand = near;
                }
                bool picked = TryPick(cand, rng, out var v) || TryPick(pool, rng, out v);
                res[i] = new Choice { variant = v, hasVariant = picked, depthScale = fit[i].scale };
            }

            // Pass 2: exposure from row ends and height steps
            var heights = res.Select(c => c.hasVariant ? c.variant.Height : 0f).ToArray();
            for (int i = 0; i < n; i++)
            {
                bool l = lots[i].openLeft || (i == 0 ? cornerLeft : heights[i] > heights[i - 1] + ExposeStep);
                bool r = lots[i].openRight || (i == n - 1 ? cornerRight : heights[i] > heights[i + 1] + ExposeStep);
                res[i].exposedLeft = l;
                res[i].exposedRight = r;
                if (!l && !r) continue;

                string tag = Tag(l, r);
                var pool = tubes.Where(v => (tag == "LR" ? !string.IsNullOrEmpty(v.Exposed) : v.Exposed == tag) &&
                                            Mathf.Approximately(v.Depth, fit[i].bucket)).ToArray();
                if (pool.Length == 0)
                    pool = tubes.Where(v => v.Exposed == tag).ToArray();
                if (pool.Length == 0) continue;

                int floors = res[i].hasVariant ? res[i].variant.Floors : 3;
                string leftId = (i > 0 && res[i - 1].hasVariant) ? res[i - 1].variant.VariantId : null;
                string rightId = (i < n - 1 && res[i + 1].hasVariant) ? res[i + 1].variant.VariantId : null;
                var distinct = pool.Where(v => v.VariantId != leftId && v.VariantId != rightId).ToArray();
                if (distinct.Length > 0) pool = distinct;

                int bestDiff = pool.Min(v => Mathf.Abs(v.Floors - floors));
                var nearFloor = pool.Where(v => Mathf.Abs(v.Floors - floors) <= bestDiff + 1).ToArray();
                if (TryPick(nearFloor, rng, out var v2))
                {
                    var f2 = FitDepth(new[] { v2.Depth }, lots[i].depth, v2.DepthScale);
                    res[i].variant = v2;
                    res[i].hasVariant = true;
                    res[i].depthScale = f2.scale;
                }
            }
            return res;
        }

        private static bool TryPick(BuildingVariantSpec[] pool, System.Random rng, out BuildingVariantSpec chosen)
        {
            if (pool == null || pool.Length == 0)
            {
                chosen = default;
                return false;
            }
            chosen = pool[rng.Next(pool.Length)];
            return true;
        }
    }
}
