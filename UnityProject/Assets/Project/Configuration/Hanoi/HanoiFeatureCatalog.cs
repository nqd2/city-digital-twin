using System;
using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.Geometry.Unity.Materials;
using UnityEngine;

namespace Project.Configuration.Hanoi
{
    /// <summary>
    /// Regional ScriptableObject mapping every <see cref="FeatureVisualCategory"/> and the toggleable
    /// technical overlay layer to customizable URP-safe materials without destroying persistent assets.
    /// </summary>
    [CreateAssetMenu(fileName = "HanoiFeatureCatalog", menuName = "CityDigitalTwin/Hanoi Feature Catalog")]
    public class HanoiFeatureCatalog : ScriptableObject, IFeatureMaterialProvider
    {
        [Serializable]
        public struct CategoryMaterialEntry
        {
            public FeatureVisualCategory Category;
            public Material Material;
        }

        [Header("Per-Category Feature Materials")]
        public List<CategoryMaterialEntry> CategoryMaterials = new List<CategoryMaterialEntry>();

        [Header("Technical Overlay Material (Disabled by Default)")]
        public Material TechnicalOverlayMaterial;

        private readonly Dictionary<FeatureVisualCategory, Material> _overrideLookup =
            new Dictionary<FeatureVisualCategory, Material>();
        private readonly Dictionary<FeatureVisualCategory, Material> _generatedFallbacks =
            new Dictionary<FeatureVisualCategory, Material>();
        private Material _generatedTechnicalFallback;
        private bool _lookupBuilt;

        public Material GetFeatureMaterial(FeatureVisualCategory category)
        {
            EnsureLookup();
            if (_overrideLookup.TryGetValue(category, out Material assigned) && assigned != null)
            {
                return assigned;
            }

            if (_generatedFallbacks.TryGetValue(category, out Material cached) && cached != null)
            {
                return cached;
            }

            Color c = DefaultColorForCategory(category);
            Material mat = CreateUrpMaterial(
                $"HanoiFeature_{category}",
                c,
                smoothness: DefaultSmoothnessForCategory(category),
                metallic: DefaultMetallicForCategory(category));
            _generatedFallbacks[category] = mat;
            return mat;
        }

        public Material GetTechnicalOverlayMaterial()
        {
            if (TechnicalOverlayMaterial != null)
            {
                return TechnicalOverlayMaterial;
            }

            if (_generatedTechnicalFallback == null)
            {
                _generatedTechnicalFallback = CreateUrpMaterial(
                    "HanoiFeature_TechnicalOverlay",
                    new Color(0.95f, 0.25f, 0.85f, 1f),
                    smoothness: 0.2f,
                    metallic: 0f);
            }
            return _generatedTechnicalFallback;
        }

        public void RebuildLookup()
        {
            _lookupBuilt = false;
            EnsureLookup();
        }

        private void OnValidate()
        {
            _lookupBuilt = false;
        }

        private void OnDisable()
        {
            ClearGeneratedFallbacks();
        }

        private void OnDestroy()
        {
            ClearGeneratedFallbacks();
        }

        private void EnsureLookup()
        {
            if (_lookupBuilt) return;
            _overrideLookup.Clear();
            if (CategoryMaterials != null)
            {
                for (int i = 0; i < CategoryMaterials.Count; i++)
                {
                    var entry = CategoryMaterials[i];
                    if (entry.Material != null)
                    {
                        _overrideLookup[entry.Category] = entry.Material;
                    }
                }
            }
            _lookupBuilt = true;
        }

        private void ClearGeneratedFallbacks()
        {
            foreach (var kv in _generatedFallbacks)
            {
                DestroyOwned(kv.Value);
            }
            _generatedFallbacks.Clear();
            DestroyOwned(_generatedTechnicalFallback);
            _generatedTechnicalFallback = null;
        }

        private static void DestroyOwned(Material mat)
        {
            if (mat == null) return;
            if (Application.isPlaying) Destroy(mat);
            else DestroyImmediate(mat);
        }

        private static Material CreateUrpMaterial(string name, Color color, float smoothness, float metallic)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit")
                            ?? Shader.Find("Standard")
                            ?? Shader.Find("Diffuse");
            var mat = new Material(shader) { name = name, color = color };
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
            return mat;
        }

        public static Color DefaultColorForCategory(FeatureVisualCategory category)
        {
            switch (category)
            {
                case FeatureVisualCategory.CivilConcrete: return new Color(0.64f, 0.64f, 0.62f);
                case FeatureVisualCategory.SteelMetal: return new Color(0.36f, 0.39f, 0.43f);
                case FeatureVisualCategory.TimberWood: return new Color(0.45f, 0.31f, 0.19f);
                case FeatureVisualCategory.TransitAccent: return new Color(0.18f, 0.42f, 0.68f);
                case FeatureVisualCategory.SignalRed: return new Color(0.78f, 0.16f, 0.14f);
                case FeatureVisualCategory.SignalAmber: return new Color(0.92f, 0.68f, 0.12f);
                case FeatureVisualCategory.SignalGreen: return new Color(0.16f, 0.64f, 0.26f);
                case FeatureVisualCategory.GlassCanopy: return new Color(0.56f, 0.74f, 0.84f);
                case FeatureVisualCategory.AsphaltPaving: return new Color(0.24f, 0.25f, 0.27f);
                case FeatureVisualCategory.UtilityConcrete: return new Color(0.56f, 0.57f, 0.55f);
                case FeatureVisualCategory.PowerLineCable: return new Color(0.12f, 0.12f, 0.13f);
                case FeatureVisualCategory.BuildingPartWall: return new Color(0.82f, 0.79f, 0.72f);
                case FeatureVisualCategory.PoiSignboard: return new Color(0.88f, 0.46f, 0.16f);
                case FeatureVisualCategory.SportsSurface: return new Color(0.22f, 0.54f, 0.34f);
                case FeatureVisualCategory.WaterSurface: return new Color(0.16f, 0.44f, 0.64f);
                case FeatureVisualCategory.FoliageCanopy: return new Color(0.22f, 0.46f, 0.20f);
                case FeatureVisualCategory.NaturalGround: return new Color(0.42f, 0.50f, 0.30f);
                default: return new Color(0.60f, 0.60f, 0.60f);
            }
        }

        private static float DefaultSmoothnessForCategory(FeatureVisualCategory category)
        {
            switch (category)
            {
                case FeatureVisualCategory.GlassCanopy:
                case FeatureVisualCategory.WaterSurface: return 0.82f;
                case FeatureVisualCategory.SteelMetal: return 0.55f;
                case FeatureVisualCategory.SignalRed:
                case FeatureVisualCategory.SignalAmber:
                case FeatureVisualCategory.SignalGreen:
                case FeatureVisualCategory.PoiSignboard: return 0.45f;
                default: return 0.20f;
            }
        }

        private static float DefaultMetallicForCategory(FeatureVisualCategory category)
        {
            return category == FeatureVisualCategory.SteelMetal ? 0.65f : 0.0f;
        }
    }
}
