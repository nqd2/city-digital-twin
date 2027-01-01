using UnityEngine;

namespace Project.Foundation.Rendering
{
    /// <summary>
    /// Canonical Unity layer assignments for per-layer spherical distance culling
    /// (<see cref="Camera.layerCullDistances"/>).
    /// Layers 8..11 are reserved in <c>ProjectSettings/TagManager.asset</c>.
    /// </summary>
    public static class RenderCullingLayers
    {
        public const int DefaultLayer = 0;
        public const int ClutterLayer = 8;      // Tea-stall chairs, tables, trash bins, planters
        public const int PedestrianLayer = 9;   // Rigged PS2 pedestrians & traffic police
        public const int StreetPropsLayer = 10; // Street trees, poles, stalls, powerlines
        public const int BuildingsLayer = 11;   // Detailed LOD0 OSM & infill buildings

        public static void SetLayerRecursive(GameObject root, int layer)
        {
            if (root == null || layer < 0 || layer > 31) return;
            Transform t = root.transform;
            root.layer = layer;
            int count = t.childCount;
            for (int i = 0; i < count; i++)
            {
                SetLayerRecursive(t.GetChild(i).gameObject, layer);
            }
        }

        public static float[] BuildLayerCullDistances(bool ultraPreset, float farClip, float minBuildingCullDistance = 0f)
        {
            var distances = new float[32];
            distances[ClutterLayer] = ultraPreset ? 85f : 55f;
            distances[PedestrianLayer] = ultraPreset ? 100f : 70f;
            distances[StreetPropsLayer] = ultraPreset ? 240f : 180f;
            // Never cull active LOD0 buildings via spherical layer distance before LOD1 replaces them
            // (prevents high-altitude overhead LOD holes when 3D distance exceeds 2D streaming rings).
            distances[BuildingsLayer] = Mathf.Max(farClip, minBuildingCullDistance);
            return distances;
        }
    }
}
