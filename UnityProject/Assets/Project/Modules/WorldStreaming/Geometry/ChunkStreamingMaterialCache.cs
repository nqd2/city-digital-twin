using System;
using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.Geometry.Unity.Resources;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.WorldStreaming.Geometry
{
    /// <summary>
    /// Per-upload-job material resolver and fallback cache.
    /// Shared catalog materials are registered as borrowed on <see cref="GeometryResourceOwner"/>,
    /// while synthesized fallback materials are registered as owned for deterministic disposal.
    /// </summary>
    internal sealed class ChunkStreamingMaterialCache
    {
        private readonly ChunkMaterialProviders _providers;
        private readonly GeometryResourceOwner _owner;

        private Material _asphaltMat;
        private Material _sidewalkMat;
        private Material _kerbMat;
        private Material _yellowMarkMat;
        private Material _whiteMarkMat;
        private Material _groundMat;
        private Material _waterMat;
        private Material _landMat;
        private Material _lod1BuildingMat;
        private Material _technicalOverlayMat;
        private readonly Dictionary<FeatureVisualCategory, Material> _featureMatCache =
            new Dictionary<FeatureVisualCategory, Material>();

        public ChunkStreamingMaterialCache(ChunkMaterialProviders providers, GeometryResourceOwner owner)
        {
            _providers = providers ?? throw new ArgumentNullException(nameof(providers));
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        }

        public Material GetAsphaltMaterial() =>
            GetOrFallback(ref _asphaltMat, _providers.Roads?.GetAsphaltMaterial(), "Streaming_Asphalt", new Color(0.22f, 0.23f, 0.25f));

        public Material GetSidewalkMaterial() =>
            GetOrFallback(ref _sidewalkMat, _providers.Roads?.GetSidewalkMaterial(), "Streaming_Sidewalk", new Color(0.72f, 0.72f, 0.70f));

        public Material GetKerbMaterial() =>
            GetOrFallback(ref _kerbMat, _providers.Roads?.GetKerbMaterial(), "Streaming_Kerb", new Color(0.58f, 0.58f, 0.58f));

        public Material GetYellowMarkingMaterial() =>
            GetOrFallback(ref _yellowMarkMat, null, "Streaming_MarkingYellow", new Color(0.95f, 0.78f, 0.12f));

        public Material GetWhiteMarkingMaterial() =>
            GetOrFallback(ref _whiteMarkMat, null, "Streaming_MarkingWhite", new Color(0.95f, 0.95f, 0.95f));

        public Material GetGroundMaterial() =>
            GetOrFallback(ref _groundMat, _providers.Environment?.GetGroundPlaneMaterial(), "Streaming_Ground", new Color(0.32f, 0.36f, 0.30f));

        public Material GetWaterMaterial() =>
            GetOrFallback(ref _waterMat, _providers.Environment?.GetWaterLakeMaterial(), "Streaming_Water", new Color(0.18f, 0.36f, 0.52f));

        public Material GetLod1BuildingMaterial()
        {
            if (_providers.VertexColorShader == null)
            {
                return GetOrFallback(ref _lod1BuildingMat, null, "Streaming_Lod1BuildingProxy", new Color(.68f, .61f, .51f));
            }
            if (_lod1BuildingMat == null)
            {
                _lod1BuildingMat = new Material(_providers.VertexColorShader) { name = "Streaming_Lod1BuildingProxy" };
                _owner.RegisterOwnedMaterial(_lod1BuildingMat);
            }
            return _lod1BuildingMat;
        }

        public Material GetLandMaterial(LandAreaKind kind)
        {
            Material provided = null;
            if (_providers.Environment != null)
            {
                switch (kind)
                {
                    case LandAreaKind.Park:
                    case LandAreaKind.Garden:
                    case LandAreaKind.Forest:
                        provided = _providers.Environment.GetParkMaterial();
                        break;
                    case LandAreaKind.Grass:
                        provided = _providers.Environment.GetGrassMaterial();
                        break;
                    case LandAreaKind.Square:
                        provided = _providers.Environment.GetPlazaMaterial();
                        break;
                    case LandAreaKind.Parking:
                        provided = _providers.Environment.GetParkingMaterial();
                        break;
                    default:
                        provided = _providers.Environment.GetParkMaterial();
                        break;
                }
            }
            return GetOrFallback(ref _landMat, provided, "Streaming_Land", new Color(0.30f, 0.48f, 0.28f));
        }

        public Material GetFeatureMaterial(FeatureVisualCategory category)
        {
            Material provided = _providers.Features?.GetFeatureMaterial(category);
            if (provided != null)
            {
                _owner.RegisterSharedMaterialIfUntracked(provided);
                return provided;
            }
            if (!_featureMatCache.TryGetValue(category, out Material cached) || cached == null)
            {
                Shader shader = ResolveFallbackShader();
                cached = new Material(shader) { name = $"Streaming_Feature_{category}", color = new Color(0.62f, 0.62f, 0.62f) };
                _owner.RegisterOwnedMaterial(cached);
                _featureMatCache[category] = cached;
            }
            return cached;
        }

        public Material GetTechnicalOverlayMaterial() =>
            GetOrFallback(ref _technicalOverlayMat, _providers.Features?.GetTechnicalOverlayMaterial(),
                "Streaming_TechnicalOverlay", new Color(0.95f, 0.25f, 0.85f));

        private Material GetOrFallback(ref Material cache, Material provided, string fallbackName, Color color)
        {
            if (provided != null)
            {
                _owner.RegisterSharedMaterialIfUntracked(provided);
                return provided;
            }
            if (cache == null)
            {
                Shader shader = ResolveFallbackShader();
                cache = new Material(shader) { name = fallbackName, color = color };
                _owner.RegisterOwnedMaterial(cache);
            }
            return cache;
        }

        private static Shader ResolveFallbackShader()
        {
            return Shader.Find("Universal Render Pipeline/Lit")
                   ?? Shader.Find("Standard")
                   ?? Shader.Find("Diffuse");
        }
    }
}
