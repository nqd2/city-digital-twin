using System;
using System.Collections.Generic;
using System.Linq;
using Project.Geometry.Core.Buildings;
using Project.Geometry.Core.Common;
using Project.Geometry.Unity.Materials;
using Project.Geometry.Unity.Resources;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Unity
{
    /// <summary>
    /// Runtime Unity scene builder for hybrid tube-house prefabs, procedural tower/trim-sheet buildings,
    /// and legacy solid-color buildings (zero UnityEditor dependencies).
    /// </summary>
    public sealed class BuildingSceneBuilder : IDisposable
    {
        private sealed class LegacyMaterialSet
        {
            public Material[] WallMaterials;
            public Material GreyMat;
            public Material RoofMat;
        }

        private static readonly int[] ColorWeights = { 7, 5, 1, 7, 1, 1, 3, 10 };
        private const int TotalWeight = 35;

        private readonly IBuildingMaterialProvider _materials;
        private readonly IBuildingVariantCatalog _variantCatalog;
        private readonly IBuildingVariantMeshProvider _variantMeshProvider;
        private readonly IBuildingPrefabProvider _prefabProvider;
        private readonly Func<GameObject, Transform, GameObject> _prefabInstantiator;
        private readonly IPolygonTriangulator2D _triangulator;
        private readonly Func<string, Material> _legacyMaterialResolver;

        public bool GenerateColliders = true;
        public bool TwoSidedWalls = true;
        public BuildingStyleMode StyleMode = BuildingStyleMode.HanoiHybrid;
        public float BaseElevationY = 0.0f;
        public IReadOnlyList<CanonicalRoadSegment> RoadSegments { get; set; }
        public BuildingClearanceMap Clearance { get; set; }

        private GeometryResourceOwner _builderFallbackOwner;
        private LegacyMaterialSet _defaultLegacyMaterials;
        private Material _facadeKitMat;
        private readonly Dictionary<GameObject, Vector4> _prefabLocalXzBoundsCache = new Dictionary<GameObject, Vector4>();

        public BuildingSceneBuilder(
            IBuildingMaterialProvider materials,
            IBuildingVariantCatalog variantCatalog = null,
            IBuildingVariantMeshProvider variantMeshProvider = null,
            IPolygonTriangulator2D triangulator = null,
            Func<string, Material> legacyMaterialResolver = null,
            IBuildingPrefabProvider prefabProvider = null,
            Func<GameObject, Transform, GameObject> prefabInstantiator = null)
        {
            _materials = materials;
            _variantCatalog = variantCatalog;
            _variantMeshProvider = variantMeshProvider;
            _prefabProvider = prefabProvider;
            _prefabInstantiator = prefabInstantiator ?? DefaultRuntimeInstantiate;
            _triangulator = triangulator ?? EarClippingTriangulator2D.Instance;
            _legacyMaterialResolver = legacyMaterialResolver;
        }

        private static GameObject DefaultRuntimeInstantiate(GameObject prefab, Transform parent)
        {
            return UnityEngine.Object.Instantiate(prefab, parent);
        }

        public void Dispose()
        {
            _builderFallbackOwner?.Dispose();
            _builderFallbackOwner = null;
            _defaultLegacyMaterials = null;
            _prefabLocalXzBoundsCache.Clear();
        }

        private LegacyMaterialSet GetOrCreateLegacyMaterials(GeometryResourceOwner instanceOwner, ref LegacyMaterialSet instanceSet)
        {
            if (instanceOwner != null)
            {
                if (instanceSet == null)
                {
                    instanceSet = CreateLegacyMaterialSet(instanceOwner);
                }
                return instanceSet;
            }

            if (_defaultLegacyMaterials == null)
            {
                _builderFallbackOwner = new GeometryResourceOwner();
                _defaultLegacyMaterials = CreateLegacyMaterialSet(_builderFallbackOwner);
            }
            return _defaultLegacyMaterials;
        }

        private LegacyMaterialSet CreateLegacyMaterialSet(GeometryResourceOwner owner)
        {
            var beigeMat = LoadLegacyMaterial("Beige", new Color(0.85f, 0.82f, 0.75f), owner);
            var brownMat = LoadLegacyMaterial("Brown", new Color(0.55f, 0.42f, 0.32f), owner);
            var creamMat = LoadLegacyMaterial("Cream", new Color(0.95f, 0.92f, 0.85f), owner);
            var greyMat = LoadLegacyMaterial("Grey", new Color(0.60f, 0.60f, 0.65f), owner);
            var peachMat = LoadLegacyMaterial("Peach", new Color(0.93f, 0.78f, 0.70f), owner);
            var pinkMat = LoadLegacyMaterial("Pink", new Color(0.90f, 0.75f, 0.75f), owner);
            var redMat = LoadLegacyMaterial("Red", new Color(0.75f, 0.35f, 0.30f), owner);
            var whiteMat = LoadLegacyMaterial("White Wall", new Color(0.92f, 0.92f, 0.92f), owner);
            var roofMat = LoadLegacyMaterial("Roof", new Color(0.40f, 0.25f, 0.20f), owner);

            return new LegacyMaterialSet
            {
                WallMaterials = new[] { beigeMat, brownMat, creamMat, greyMat, peachMat, pinkMat, redMat, whiteMat },
                GreyMat = greyMat,
                RoofMat = roofMat
            };
        }

        private Material GetKitMaterial(GeometryResourceOwner owner)
        {
            if (_facadeKitMat == null && _materials != null)
            {
                _facadeKitMat = _materials.GetFacadeKitMaterial();
            }
            if (owner != null && _facadeKitMat != null)
            {
                owner.RegisterSharedMaterialIfUntracked(_facadeKitMat);
            }
            return _facadeKitMat;
        }

        private Material LoadLegacyMaterial(string name, Color fallbackColor, GeometryResourceOwner owner)
        {
            Material mat = UnityEngine.Resources.Load<Material>(name);
            if (mat == null && _legacyMaterialResolver != null)
                mat = _legacyMaterialResolver(name);

            bool isUrp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null;
            if (mat != null && isUrp && mat.shader != null && mat.shader.name.Equals("Standard", StringComparison.OrdinalIgnoreCase))
            {
                if (mat.HasProperty("_Color")) fallbackColor = mat.color;
                mat = null;
            }
            if (mat == null)
            {
                var shader = Shader.Find("Universal Render Pipeline/Lit")
                             ?? Shader.Find("Standard")
                             ?? Shader.Find("Diffuse");
                mat = new Material(shader) { name = name, color = fallbackColor };
                owner?.RegisterOwnedMaterial(mat);
            }
            else
            {
                owner?.RegisterSharedMaterialIfUntracked(mat);
            }
            return mat;
        }

        public void GenerateBuildings(IList<CanonicalBuilding> buildings, Transform parent, GeometryResourceOwner owner = null)
        {
            if (buildings == null || buildings.Count == 0 || parent == null) return;

            LegacyMaterialSet instanceLegacySet = null;
            for (int i = 0; i < buildings.Count; i++)
            {
                var building = buildings[i];
                if (building?.FootprintLocal == null || building.FootprintLocal.Length < 3) continue;

                try
                {
                    GenerateSingleBuildingInternal(building, parent, owner, ref instanceLegacySet);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[BuildingSceneBuilder] Failed to generate building {building.OsmWayId}: {ex.Message}");
                }
            }
        }

        public IBuildingGeometryInstance BuildInstance(
            IList<CanonicalBuilding> buildings,
            Transform parent = null,
            Func<UnityEngine.Object, bool> isPersistentAsset = null,
            bool propagateErrors = false)
        {
            var owner = new GeometryResourceOwner(isPersistentAsset);
            try
            {
                var root = new GameObject("Buildings");
                if (parent != null) root.transform.SetParent(parent, false);
                owner.SetRoot(root);

                var refs = new BuildingSceneReferences { Root = root };
                LegacyMaterialSet instanceLegacySet = null;

                if (buildings != null)
                {
                    for (int i = 0; i < buildings.Count; i++)
                    {
                        var building = buildings[i];
                        if (building?.FootprintLocal == null || building.FootprintLocal.Length < 3) continue;

                        if (propagateErrors)
                        {
                            var go = GenerateSingleBuildingInternal(building, root.transform, owner, ref instanceLegacySet);
                            refs.AddBuildingObject(go);
                        }
                        else
                        {
                            try
                            {
                                var go = GenerateSingleBuildingInternal(building, root.transform, owner, ref instanceLegacySet);
                                refs.AddBuildingObject(go);
                            }
                            catch (Exception ex)
                            {
                                Debug.LogWarning($"[BuildingSceneBuilder] Failed to generate building {building.OsmWayId}: {ex.Message}");
                            }
                        }
                    }
                }

                return new BuildingGeometryInstance(root, refs, owner);
            }
            catch
            {
                owner.Dispose();
                throw;
            }
        }

        public GameObject GenerateSingleBuilding(CanonicalBuilding building, Transform parent, GeometryResourceOwner owner = null)
        {
            LegacyMaterialSet instanceLegacySet = null;
            return GenerateSingleBuildingInternal(building, parent, owner, ref instanceLegacySet);
        }

        private GameObject GenerateSingleBuildingInternal(
            CanonicalBuilding building,
            Transform parent,
            GeometryResourceOwner owner,
            ref LegacyMaterialSet instanceLegacySet)
        {
            if (building?.FootprintLocal == null || building.FootprintLocal.Length < 3) return null;

            Vector3 center = building.Center;
            center.y = BaseElevationY;

            string objName = string.IsNullOrEmpty(building.Name)
                ? $"Building_{building.OsmWayId}"
                : $"Building_{building.OsmWayId} ({building.Name})";

            var cleanPts = FootprintObbSolver.CleanFootprint(building.FootprintLocal);
            if (cleanPts.Length < 3) return null;

            bool wasClipped;
            cleanPts = Clearance != null
                ? Clearance.Clip(building, cleanPts, out wasClipped)
                : BuildingRoadClearanceClipper.ClipAgainstRoads(building, cleanPts, RoadSegments, out wasClipped);
            if (cleanPts.Length < 3) return null;
            if (StyleMode == BuildingStyleMode.LegacySolidColors)
                return GenerateLegacySolidBuilding(building, parent, owner, ref instanceLegacySet, wasClipped ? cleanPts : null);
            if (wasClipped)
            {
                Vector3 sum = Vector3.zero;
                for (int i = 0; i < cleanPts.Length; i++) sum += cleanPts[i];
                center = sum / cleanPts.Length;
                center.y = BaseElevationY;
            }

            float polyArea = Mathf.Abs(FootprintObbSolver.ComputeSignedAreaXZ(cleanPts));
            Obb2D obb = FootprintObbSolver.ComputeMinimumAreaObb(cleanPts);
            float rectangularity = obb.Area > 0.1f ? Mathf.Clamp01(polyArea / obb.Area) : 0f;
            Vector2 nearestRoadDir = FootprintObbSolver.FindNearestRoadDirection(new Vector2(center.x, center.z), obb, RoadSegments);

            // A bounding box can fill a newly clipped corner back in. Only use a rectangular prefab
            // when its entire envelope is clear; otherwise extrude the actual retained footprint.
            if (StyleMode == BuildingStyleMode.HanoiHybrid && (!wasClipped || rectangularity >= 0.9999f))
            {
                var prefabGo = TryGenerateTubeHouseFromFootprint(building, objName, obb, rectangularity, nearestRoadDir, parent, owner);
                if (prefabGo != null) return prefabGo;
            }

            var bp = BuildingExtrusionBuilder.BuildHanoiProceduralBlueprint(
                building, $"{objName}_Mesh", cleanPts, center, polyArea, nearestRoadDir,
                _materials?.TrimAtlas, _triangulator);
            if (bp == null || bp.IsEmpty) return null;

            Material kitMat = GetKitMaterial(owner);
            var go = UnityMeshFactory.CreateMultiMaterialMeshObject(
                objName, null, bp, new[] { kitMat, kitMat }, addCollider: GenerateColliders, owner: owner);
            if (go != null)
            {
                go.transform.position = center;
                if (parent != null) go.transform.SetParent(parent, true);
            }
            return go;
        }

        private GameObject TryGenerateTubeHouseFromFootprint(
            CanonicalBuilding building,
            string objName,
            Obb2D obb,
            float rectangularity,
            Vector2 nearestRoadDir,
            Transform parent,
            GeometryResourceOwner owner)
        {
            // Require high rectangularity (>= 0.92) so L-shaped/notched OSM footprints use exact procedural
            // extrusion instead of expanding a rectangular prefab OBB into neighboring buildings.
            if (_variantCatalog == null || (_variantMeshProvider == null && _prefabProvider == null) ||
                rectangularity < 0.92f || building.BuildingLevels > 7.5f || building.MinHeight > 0.05f)
                return null;

            float dotU = Mathf.Abs(Vector2.Dot(nearestRoadDir, obb.AxisU));
            float dotV = Mathf.Abs(Vector2.Dot(nearestRoadDir, obb.AxisV));

            Vector2 facadeDir2D;
            float frontage;
            float lotDepth;

            if (dotU >= dotV)
            {
                facadeDir2D = Vector2.Dot(nearestRoadDir, obb.AxisU) >= 0f ? obb.AxisU : -obb.AxisU;
                frontage = obb.SizeV;
                lotDepth = obb.SizeU;
            }
            else
            {
                facadeDir2D = Vector2.Dot(nearestRoadDir, obb.AxisV) >= 0f ? obb.AxisV : -obb.AxisV;
                frontage = obb.SizeU;
                lotDepth = obb.SizeV;
            }

            if (frontage < 2.8f || frontage > 7.5f || lotDepth < 5.5f || lotDepth > 22.0f)
                return null;

            var library = _variantCatalog.GetBuildingVariants();
            if (library == null || library.Count == 0) return null;

            var tubes = library.Where(v => v.IsValid && v.Type == "tube").ToList();
            if (tubes.Count == 0) return null;

            int targetFloors = Mathf.Clamp(Mathf.RoundToInt(Mathf.Max(2f, building.BuildingLevels)), 2, 5);
            var buckets = tubes.Select(v => v.Depth).ToArray();
            var range = tubes[0].DepthScale;
            var fit = TubeHousePicker.FitDepth(buckets, lotDepth, range);

            int hash = (int)(building.OsmWayId & 0x7FFFFFFF);
            var candidates = tubes.Where(v => Mathf.Approximately(v.Depth, fit.bucket)).ToList();
            if (candidates.Count == 0) candidates = tubes;

            int bestFloorDiff = candidates.Min(v => Mathf.Abs(v.Floors - targetFloors));
            var floorMatches = candidates.Where(v => Mathf.Abs(v.Floors - targetFloors) <= bestFloorDiff).ToList();
            var chosen = floorMatches[hash % floorMatches.Count];

            const float footprintInsetMeters = 0.06f;

            // Local +X of Quaternion.LookRotation((fx, 0, fz), up) is Cross(up, forward) = (+fz, -fx).
            Vector2 right2D = new Vector2(facadeDir2D.y, -facadeDir2D.x);
            Vector2 facadeOrigin2D = obb.Center + facadeDir2D * (lotDepth * 0.5f);
            var tangent = new Vector2(-facadeDir2D.y, facadeDir2D.x);
            if (Clearance != null)
            {
                if (Clearance.LimitDepth(facadeOrigin2D, tangent, facadeDir2D, frontage, lotDepth, chosen.Height) < lotDepth - 0.001f)
                    return null;

                // Reject rectangular prefab if its actual inset mesh envelope would intrude into any neighboring OSM building.
                Vector2 halfW = right2D * Mathf.Max(0.25f, frontage * 0.5f - footprintInsetMeters);
                Vector2 halfD = facadeDir2D * Mathf.Max(0.25f, lotDepth * 0.5f - footprintInsetMeters);
                var obbCcw = new[]
                {
                    obb.Center - halfW - halfD,
                    obb.Center + halfW - halfD,
                    obb.Center + halfW + halfD,
                    obb.Center - halfW + halfD
                };
                if (Clearance.OverlapsOtherBuilding(building, obbCcw))
                    return null;
            }

            Quaternion worldRot = Quaternion.LookRotation(new Vector3(facadeDir2D.x, 0f, facadeDir2D.y), Vector3.up);

            // Prefer instantiating multi-material LOD prefabs (e.g. LibraryV2) when IBuildingPrefabProvider is supplied.
            if (_prefabProvider != null)
            {
                GameObject variantPrefab = _prefabProvider.GetBuildingVariantPrefab(chosen.LibraryIndex);
                if (variantPrefab != null)
                {
                    Vector4 xzBounds = GetPrefabLocalXzBounds(variantPrefab, chosen);
                    if (!TryComputeContainedTransform(
                        obb.Center, facadeDir2D, right2D, frontage, lotDepth, footprintInsetMeters,
                        xzBounds.x, xzBounds.y, xzBounds.z, xzBounds.w,
                        out Vector2 fittedPos2D, out float fitScaleX, out float fitScaleZ))
                    {
                        return null;
                    }

                    Vector3 worldPos = new Vector3(fittedPos2D.x, BaseElevationY, fittedPos2D.y);
                    GameObject inst = _prefabInstantiator(variantPrefab, parent);
                    if (inst != null)
                    {
                        inst.name = objName;
                        inst.transform.SetPositionAndRotation(worldPos, worldRot);
                        inst.transform.localScale = new Vector3(fitScaleX, 1.0f, fitScaleZ);
                        owner?.RegisterSharedHierarchyAssets(inst);
                        owner?.TrackOwnedGameObject(inst);
                        return inst;
                    }
                }
            }

            if (_variantMeshProvider == null) return null;

            // Fallback scaled-mesh path: inset nominal LibraryV2 overhangs (side 4.20/4.00, front +0.72, rear -9.25)
            // and re-center using the acquired mesh's exact bounds so it stays strictly inside the OSM footprint.
            float nominalMinX = -chosen.Frontage * 0.525f;
            float nominalMaxX = chosen.Frontage * 0.525f;
            float nominalMinZ = -chosen.Depth * 1.03f;
            float nominalMaxZ = 0.72f;
            if (!TryComputeContainedTransform(
                obb.Center, facadeDir2D, right2D, frontage, lotDepth, footprintInsetMeters,
                nominalMinX, nominalMaxX, nominalMinZ, nominalMaxZ,
                out Vector2 fallbackPos2D, out float scaleX, out float scaleZ))
            {
                return null;
            }

            Mesh mesh = _variantMeshProvider.AcquireTwoSubmeshVariantMesh(chosen.LibraryIndex, scaleX, scaleZ, out bool callerOwnsMesh);
            if (mesh == null) return null;

            if (!callerOwnsMesh)
            {
                owner?.RegisterSharedMesh(mesh);
                mesh = UnityEngine.Object.Instantiate(mesh);
                callerOwnsMesh = true;
            }

            if (callerOwnsMesh)
            {
                owner?.RegisterOwnedMesh(mesh);
            }

            Bounds mb = mesh.bounds;
            if (mb.size.x > 0.05f && mb.size.z > 0.05f)
            {
                float meshCenterX = (mb.min.x + mb.max.x) * 0.5f;
                float meshFrontZ = Mathf.Max(0f, mb.max.z);
                fallbackPos2D = obb.Center
                    + facadeDir2D * (lotDepth * 0.5f - footprintInsetMeters - meshFrontZ)
                    - right2D * meshCenterX;
            }

            Vector3 fallbackWorldPos = new Vector3(fallbackPos2D.x, BaseElevationY, fallbackPos2D.y);

            int vCount = mesh.vertexCount;
            var uv2 = new Vector4[vCount];
            Vector4 seedVal = new Vector4(fallbackWorldPos.x, fallbackWorldPos.y, fallbackWorldPos.z, 2.0f);
            for (int i = 0; i < vCount; i++) uv2[i] = seedVal;
            mesh.SetUVs(2, uv2);

            var go = new GameObject(objName);
            go.transform.SetPositionAndRotation(fallbackWorldPos, worldRot);
            if (parent != null) go.transform.SetParent(parent, true);

            var mf = go.AddComponent<MeshFilter>();
            Material kitMat = GetKitMaterial(owner);
            go.AddComponent<MeshRenderer>().sharedMaterials = new[] { kitMat, kitMat };

            MeshCollider mc = GenerateColliders ? go.AddComponent<MeshCollider>() : null;
            if (owner != null)
            {
                owner.AttachMesh(mf, mc, mesh, ownsMesh: callerOwnsMesh);
            }
            else
            {
                mf.sharedMesh = mesh;
                if (mc != null) mc.sharedMesh = mesh;
            }

            return go;
        }

        private Vector4 GetPrefabLocalXzBounds(GameObject prefab, BuildingVariantSpec chosen)
        {
            if (_prefabLocalXzBoundsCache.TryGetValue(prefab, out Vector4 cached))
                return cached;

            float minX = float.MaxValue, maxX = float.MinValue;
            float minZ = float.MaxValue, maxZ = float.MinValue;
            bool found = false;

            var mfs = prefab.GetComponentsInChildren<MeshFilter>(true);
            Matrix4x4 rootInv = prefab.transform.worldToLocalMatrix;

            // Prefer LOD0 mesh if present (exact visual detail extents including awnings/eaves);
            // otherwise union all MeshFilters under the prefab.
            MeshFilter lod0 = null;
            for (int i = 0; i < mfs.Length; i++)
            {
                if (mfs[i] != null && mfs[i].sharedMesh != null && mfs[i].name.EndsWith("_LOD0"))
                {
                    lod0 = mfs[i];
                    break;
                }
            }

            if (lod0 != null)
            {
                AccumulateMeshLocalXzBounds(lod0, rootInv, ref minX, ref maxX, ref minZ, ref maxZ, ref found);
            }
            else
            {
                for (int i = 0; i < mfs.Length; i++)
                {
                    if (mfs[i] != null && mfs[i].sharedMesh != null)
                    {
                        AccumulateMeshLocalXzBounds(mfs[i], rootInv, ref minX, ref maxX, ref minZ, ref maxZ, ref found);
                    }
                }
            }

            Vector4 result = found && (maxX - minX) > 0.1f && (maxZ - minZ) > 0.1f
                ? new Vector4(minX, maxX, minZ, maxZ)
                : new Vector4(
                    -Mathf.Max(chosen.Frontage, 1f) * 0.525f,
                    Mathf.Max(chosen.Frontage, 1f) * 0.525f,
                    -Mathf.Max(chosen.Depth, 1f) * 1.03f,
                    0.72f);

            _prefabLocalXzBoundsCache[prefab] = result;
            return result;
        }

        private static void AccumulateMeshLocalXzBounds(
            MeshFilter mf,
            Matrix4x4 rootInv,
            ref float minX,
            ref float maxX,
            ref float minZ,
            ref float maxZ,
            ref bool found)
        {
            Bounds b = mf.sharedMesh.bounds;
            Matrix4x4 xform = rootInv * mf.transform.localToWorldMatrix;
            Vector3 c = b.center;
            Vector3 e = b.extents;
            for (int sx = -1; sx <= 1; sx += 2)
            for (int sy = -1; sy <= 1; sy += 2)
            for (int sz = -1; sz <= 1; sz += 2)
            {
                Vector3 localCorner = xform.MultiplyPoint3x4(new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z));
                if (localCorner.x < minX) minX = localCorner.x;
                if (localCorner.x > maxX) maxX = localCorner.x;
                if (localCorner.z < minZ) minZ = localCorner.z;
                if (localCorner.z > maxZ) maxZ = localCorner.z;
            }
            found = true;
        }

        private static bool TryComputeContainedTransform(
            Vector2 obbCenter,
            Vector2 facadeDir2D,
            Vector2 right2D,
            float frontage,
            float lotDepth,
            float insetMeters,
            float meshMinX,
            float meshMaxX,
            float meshMinZ,
            float meshMaxZ,
            out Vector2 worldPos2D,
            out float scaleX,
            out float scaleZ)
        {
            float targetW = Mathf.Max(0.5f, frontage - insetMeters * 2f);
            float targetD = Mathf.Max(0.5f, lotDepth - insetMeters * 2f);
            float meshW = Mathf.Max(0.1f, meshMaxX - meshMinX);
            float meshD = Mathf.Max(0.1f, meshMaxZ - meshMinZ);

            scaleX = targetW / meshW;
            scaleZ = Mathf.Min(targetD / meshD, 1.18f);
            if (scaleZ < 0.35f)
            {
                worldPos2D = default;
                return false;
            }

            float meshCenterX = (meshMinX + meshMaxX) * 0.5f;
            float meshFrontZ = Mathf.Max(0f, meshMaxZ);
            worldPos2D = obbCenter
                + facadeDir2D * (lotDepth * 0.5f - insetMeters - meshFrontZ * scaleZ)
                - right2D * (meshCenterX * scaleX);
            return true;
        }

        private GameObject GenerateLegacySolidBuilding(
            CanonicalBuilding building,
            Transform parent,
            GeometryResourceOwner owner,
            ref LegacyMaterialSet instanceLegacySet,
            Vector3[] clippedFootprint)
        {
            string objName = string.IsNullOrEmpty(building.Name)
                ? $"Building_{building.OsmWayId}"
                : $"Building_{building.OsmWayId} ({building.Name})";

            var bp = BuildingExtrusionBuilder.BuildLegacySolidBlueprint(building, $"{objName}_Mesh", TwoSidedWalls, _triangulator, clippedFootprint);
            if (bp == null || bp.IsEmpty) return null;

            LegacyMaterialSet legacy = GetOrCreateLegacyMaterials(owner, ref instanceLegacySet);
            Material wallMat;
            if (string.Equals(building.BuildingType, "university", StringComparison.OrdinalIgnoreCase))
            {
                wallMat = legacy.GreyMat;
            }
            else
            {
                int hash = (int)(building.OsmWayId & 0x7FFFFFFF);
                int randomWeight = hash % TotalWeight;
                int cumulativeWeight = 0;
                wallMat = legacy.WallMaterials[0];
                for (int w = 0; w < legacy.WallMaterials.Length; w++)
                {
                    cumulativeWeight += ColorWeights[w];
                    if (randomWeight < cumulativeWeight) { wallMat = legacy.WallMaterials[w]; break; }
                }
            }

            var go = UnityMeshFactory.CreateMultiMaterialMeshObject(
                objName, null, bp, new[] { wallMat, legacy.RoofMat }, addCollider: GenerateColliders, owner: owner);
            if (go != null)
            {
                go.transform.position = building.Center;
                if (parent != null) go.transform.SetParent(parent, true);
            }
            return go;
        }
    }
}
