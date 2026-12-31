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
            distances[ClutterLayer] = ultraPreset ? 135f : 85f;
            distances[PedestrianLayer] = ultraPreset ? 150f : 105f;
            distances[StreetPropsLayer] = ultraPreset ? 380f : 260f;
            float baseDist = Mathf.Min(farClip, ultraPreset ? 950f : 620f);
            distances[BuildingsLayer] = Mathf.Max(baseDist, minBuildingCullDistance);
            return distances;
        }
    }
}
