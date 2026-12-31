using Project.Geometry.Unity.Materials;
using Project.Geometry.Unity.Resources;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Unity.Roads
{
    /// <summary>
    /// Resolved material bundle for a road network build (surfaces + boundary markings).
    /// </summary>
    internal sealed class RoadMaterialSet
    {
        public Material Asphalt;
        public Material Dirt;
        public Material Pavement;
        public Material Cobblestone;
        public Material YellowMarking;
        public Material WhiteMarking;
        public Material EdgeMarking;

        public Material GetForRoadClass(RoadClass roadClass)
        {
            switch (roadClass)
            {
                case RoadClass.Footway:
                case RoadClass.Cycleway:
                    return Pavement;
                case RoadClass.LivingStreet:
                case RoadClass.Pedestrian:
                    return Cobblestone;
                case RoadClass.Track:
                case RoadClass.Unclassified:
                    return Dirt;
                default:
                    return Asphalt;
            }
        }
    }

    /// <summary>
    /// Resolves road surface and marking materials from an <see cref="IRoadMaterialProvider"/>
    /// with URP-safe fallbacks tracked by <see cref="GeometryResourceOwner"/>.
    /// </summary>
    internal static class RoadMaterialResolver
    {
        public static RoadMaterialSet Resolve(IRoadMaterialProvider provider, GeometryResourceOwner owner = null)
        {
            bool isUrp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null;

            Material asphalt = provider?.GetAsphaltMaterial();
            if (asphalt != null) owner?.RegisterSharedMaterialIfUntracked(asphalt);
            else asphalt = MaterialFallbackFactory.LoadCompatibleResourceMaterial("Asphalt", isUrp, new Color(0.2f, 0.2f, 0.22f), owner);

            Material dirt = MaterialFallbackFactory.LoadCompatibleResourceMaterial("Dirt", isUrp, new Color(0.45f, 0.35f, 0.25f), owner);

            Material pavement = provider?.GetSidewalkMaterial();
            if (pavement != null) owner?.RegisterSharedMaterialIfUntracked(pavement);
            else pavement = MaterialFallbackFactory.LoadCompatibleResourceMaterial("Pavement", isUrp, new Color(0.6f, 0.6f, 0.6f), owner);

            Material cobblestone = MaterialFallbackFactory.LoadCompatibleResourceMaterial("Cobblestone", isUrp, new Color(0.5f, 0.5f, 0.52f), owner);

            return new RoadMaterialSet
            {
                Asphalt = asphalt,
                Dirt = dirt,
                Pavement = pavement,
                Cobblestone = cobblestone,
                YellowMarking = MaterialFallbackFactory.CreateUnlitMarkingMaterial("RoadMarking_Yellow", new Color(0.95f, 0.76f, 0.10f, 1.0f), owner),
                WhiteMarking = MaterialFallbackFactory.CreateUnlitMarkingMaterial("RoadMarking_White", new Color(0.95f, 0.96f, 0.97f, 1.0f), owner),
                EdgeMarking = MaterialFallbackFactory.CreateUnlitMarkingMaterial("RoadMarking_Edge", new Color(0.85f, 0.87f, 0.91f, 1.0f), owner)
            };
        }
    }
}
