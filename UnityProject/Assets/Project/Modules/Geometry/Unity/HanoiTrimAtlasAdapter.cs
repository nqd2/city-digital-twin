using System.Collections.Generic;
using Project.Configuration.Hanoi;
using Project.Geometry.Core.Buildings;
using UnityEngine;

namespace Project.Geometry.Unity
{
    /// <summary>
    /// Adapts Hanoi configuration types (<see cref="HanoiTrimRegions"/>, <see cref="BuildingVariant"/>)
    /// to pure Geometry.Core contracts (<see cref="ITrimAtlasProvider"/>, <see cref="BuildingVariantSpec"/>).
    /// </summary>
    internal sealed class HanoiTrimAtlasAdapter : ITrimAtlasProvider
    {
        public static readonly HanoiTrimAtlasAdapter Instance = new HanoiTrimAtlasAdapter();

        public Rect GetUvRect(TrimRegion region)
        {
            return HanoiTrimRegions.GetUvRect((HanoiTrimRegions.Region)(int)region);
        }

        public Color GetVertexColor(TrimRegion region, Color? roofTint = null)
        {
            return HanoiTrimRegions.GetVertexColor((HanoiTrimRegions.Region)(int)region, roofTint);
        }

        public static List<BuildingVariantSpec> ToVariantSpecs(IReadOnlyList<BuildingVariant> variants)
        {
            var specs = new List<BuildingVariantSpec>(variants?.Count ?? 0);
            if (variants == null) return specs;

            for (int i = 0; i < variants.Count; i++)
            {
                var v = variants[i];
                if (v == null) continue;
                specs.Add(new BuildingVariantSpec(
                    libraryIndex: i,
                    variantId: v.variantId,
                    type: v.type,
                    archetype: v.archetype,
                    floors: v.floors,
                    frontage: v.frontage,
                    depth: v.depth,
                    height: v.height,
                    exposed: v.exposed,
                    top: v.top,
                    roofColor: v.roofColor,
                    ground: v.ground,
                    depthScale: v.depthScale));
            }
            return specs;
        }
    }
}
