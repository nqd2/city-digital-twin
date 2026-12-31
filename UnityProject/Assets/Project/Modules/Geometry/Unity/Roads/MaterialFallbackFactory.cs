using System;
using Project.Geometry.Unity.Resources;
using UnityEngine;

namespace Project.Geometry.Unity.Roads
{
    /// <summary>
    /// Creates URP-compatible fallback road surface and unlit road marking materials,
    /// registering every runtime-instantiated <see cref="Material"/> as Owned on <see cref="GeometryResourceOwner"/>
    /// and every loaded <see cref="UnityEngine.Resources"/> material as Shared.
    /// </summary>
    internal static class MaterialFallbackFactory
    {
        public static Material CreateUnlitMarkingMaterial(string name, Color color, GeometryResourceOwner owner = null)
        {
            var shader = Shader.Find("Universal Render Pipeline/Unlit")
                ?? Shader.Find("Unlit/Color")
                ?? Shader.Find("Sprites/Default")
                ?? Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Standard");

            var mat = new Material(shader) { name = name };
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
            owner?.RegisterOwnedMaterial(mat);
            return mat;
        }

        public static Material LoadCompatibleResourceMaterial(
            string resourceName,
            bool isUrp,
            Color fallbackColor,
            GeometryResourceOwner owner = null)
        {
            var mat = UnityEngine.Resources.Load<Material>(resourceName);
            if (mat != null)
            {
                if (!isUrp || (mat.shader != null && !mat.shader.name.Equals("Standard", StringComparison.OrdinalIgnoreCase)))
                {
                    owner?.RegisterSharedMaterialIfUntracked(mat);
                    return mat;
                }
                if (mat.HasProperty("_Color")) fallbackColor = mat.color;
            }

            var shader = Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Standard")
                ?? Shader.Find("Diffuse");

            var fallback = new Material(shader) { name = $"Road_{resourceName}" };
            fallback.color = fallbackColor;
            owner?.RegisterOwnedMaterial(fallback);
            return fallback;
        }
    }
}
